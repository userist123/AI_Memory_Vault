//! The run over a whole log: chunks in logical order, read and rendered by several threads, written in order by the calling thread.
//! Memory is bounded: at most [`window`] results exist at a time, a result that grows past [`PART_SIZE`] waits for its turn to be written.

use crate::binxml::Renderer;
use crate::container::{self, CHUNK_HEADER_SIZE, CHUNK_SIZE, Chunk, FILE_HEADER_SIZE, Number, RECORD_HEADER_SIZE, Source, read_full};
use crate::frames::{self, Code, Totals};
use std::io::{self, Write};
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};

/// A chunk's output is handed over in parts of about this size. An ordinary chunk gives 0.1 - 0.4 MiB and is handed over whole.
const PART_SIZE: usize = 1024 * 1024;
/// A larger buffer is given back to the system instead of being used again.
const KEEP_CAPACITY: usize = PART_SIZE + PART_SIZE / 2;
pub const MAX_WORKERS: usize = 8;

#[derive(Debug)]
pub enum Failure {
    /// Not a Windows event log, and why; nothing was written.
    NotALog(&'static str),
    Input,
    Output,
}

pub fn default_workers() -> usize {
    std::thread::available_parallelism().map_or(1, |n| n.get()).min(MAX_WORKERS)
}

/// How many chunks may be in work or waiting to be written.
fn window(workers: usize) -> usize {
    workers + 4
}

/// Reads the log and writes the stream. `length` = the size of the log when it was opened; what is added later is not read.
pub fn run(source: &dyn Source, length: u64, output: &mut dyn Write, workers: usize) -> Result<Totals, Failure> {
    let mut head = vec![0; FILE_HEADER_SIZE];
    let got = read_full(source, &mut head, 0).map_err(|_| Failure::Input)?;
    let header = container::file_header(&head[..got]).map_err(Failure::NotALog)?;
    drop(head);
    // At once: the host takes a long silence for an engine that hangs.
    output.write_all(frames::MAGIC).map_err(|_| Failure::Output)?;

    let log = Log { source, length };
    let chunks = log.chunks();
    let read = chunks.min(u32::MAX as u64);
    let mut totals = if read == 0 { Totals::default() } else { pipeline(log, oldest_chunk(log, read), read, output, workers)? };
    totals.bytes = length;

    let mut last = Vec::new();
    if read < chunks {
        totals.chunks_bad += 1;
        totals.problems += 1;
        frames::problem(&mut last, u32::MAX, 0, 0, 0, Code::Limit, "the file has more chunks than can be numbered");
    }
    // The header counts the chunks modulo 65536, and only a log that was closed properly counts them all; fewer chunks than it names were
    // lost. They are not in the file, so they are no damaged chunks of it.
    if let Some(named) = header.chunk_count.map(u64::from).filter(|&n| n > chunks) {
        totals.problems += 1;
        let text = format!("the file ends before chunk {} of {named}", chunks + 1);
        frames::problem(&mut last, chunks as u32, 0, 0, 0, Code::FileEndsEarly, &text);
    }
    frames::end(&mut last, &totals);
    output.write_all(&last).and_then(|()| output.flush()).map_err(|_| Failure::Output)?;
    Ok(totals)
}

/// The open file and its length at the start.
#[derive(Clone, Copy)]
struct Log<'a> {
    source: &'a dyn Source,
    length: u64,
}

impl Log<'_> {
    /// The last one may be cut.
    fn chunks(&self) -> u64 {
        self.length.saturating_sub(FILE_HEADER_SIZE as u64).div_ceil(CHUNK_SIZE as u64)
    }

    /// The bytes of a chunk that the file had at the start: all of them, but for a last chunk that is cut.
    fn size_of(&self, index: u64) -> usize {
        self.length.saturating_sub(chunk_offset(index)).min(CHUNK_SIZE as u64) as usize
    }
}

/// A full log goes on over its oldest chunk, so the oldest can be anywhere: `5 6 7 3 4`. Its place is where the log's own count is lowest;
/// Windows starts there even when the file header was not brought up to date.
fn oldest_chunk(log: Log, chunks: u64) -> u64 {
    let first = match first_number(log, 0) {
        // The count starts at 1: nothing is older.
        Number::Known(1) => return 0,
        Number::Known(first) => first,
        Number::None | Number::Unused | Number::Damaged => return lowest_number(log, chunks),
    };
    // Everything before the place counts from `first` up, everything after it is lower, or was never used.
    let (mut low, mut high) = (1, chunks);
    while low < high {
        let middle = low + (high - low) / 2;
        match first_number(log, middle) {
            Number::Known(n) if n < first => high = middle,
            Number::Unused => high = middle,
            // The chunk that was emptied to be used next lies just before the oldest one.
            Number::Known(_) | Number::None => low = middle + 1,
            Number::Damaged => return lowest_number(log, chunks),
        }
    }
    if low < chunks { low } else { 0 }
}

/// The same for a log with damaged chunks: looks at all of them.
fn lowest_number(log: Log, chunks: u64) -> u64 {
    let numbers = (0..chunks).filter_map(|index| match first_number(log, index) {
        Number::Known(n) => Some((n, index)),
        // A chunk that cannot be read is reported when its turn comes.
        Number::None | Number::Unused | Number::Damaged => None,
    });
    numbers.min().map_or(0, |(_, index)| index)
}

fn first_number(log: Log, index: u64) -> Number {
    let mut head = [0; CHUNK_HEADER_SIZE];
    match read_full(log.source, &mut head, chunk_offset(index)) {
        Ok(got) => container::first_record_number(&head[..got]),
        Err(_) => Number::Damaged,
    }
}

fn chunk_offset(index: u64) -> u64 {
    FILE_HEADER_SIZE as u64 + index * CHUNK_SIZE as u64
}

/// The result of the chunk at one position, on its way to the writer.
#[derive(Default)]
enum Slot {
    #[default]
    Waiting,
    Part(Vec<u8>),
    Last(Vec<u8>, Totals),
}

struct State {
    /// The next position to be taken by a worker, and the one the writer waits for.
    next: u64,
    head: u64,
    slots: Vec<Slot>,
    spare: Vec<Vec<u8>>,
    stop: bool,
}

struct Shared {
    state: Mutex<State>,
    /// Signalled when the writer made room, or stopped.
    room: Condvar,
    /// Signalled when a result is there.
    ready: Condvar,
}

impl Shared {
    fn lock(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// `first` = physical index of the oldest chunk; the order is `first ..`, then `.. first`.
fn pipeline(log: Log, first: u64, chunks: u64, output: &mut dyn Write, workers: usize) -> Result<Totals, Failure> {
    let workers = (workers.clamp(1, MAX_WORKERS) as u64).min(chunks) as usize;
    let window = window(workers);
    let shared = Shared {
        state: Mutex::new(State { next: 0, head: 0, slots: (0..window).map(|_| Slot::default()).collect(), spare: Vec::new(), stop: false }),
        room: Condvar::new(),
        ready: Condvar::new(),
    };
    std::thread::scope(|scope| {
        let work = || worker(&shared, log, first, chunks);
        let started = (0..workers)
            .filter(|n| std::thread::Builder::new().name(format!("chunks {n}")).stack_size(1024 * 1024).spawn_scoped(scope, work).is_ok())
            .count();
        if started == 0 {
            return Err(Failure::Input);
        }
        let written = write_in_order(&shared, chunks, output);
        shared.lock().stop = true;
        shared.room.notify_all();
        written.map_err(|_| Failure::Output)
    })
}

fn write_in_order(shared: &Shared, chunks: u64, output: &mut dyn Write) -> io::Result<Totals> {
    let mut totals = Totals::default();
    let mut head = 0;
    while head < chunks {
        let slot = {
            let mut state = shared.lock();
            let place = (head % state.slots.len() as u64) as usize;
            loop {
                match std::mem::take(&mut state.slots[place]) {
                    Slot::Waiting => state = shared.ready.wait(state).unwrap_or_else(PoisonError::into_inner),
                    slot => break slot,
                }
            }
        };
        let mut buffer = match slot {
            Slot::Waiting => continue,
            Slot::Part(buffer) => buffer,
            Slot::Last(buffer, of_chunk) => {
                totals.add(&of_chunk);
                head += 1;
                buffer
            }
        };
        output.write_all(&buffer)?;
        buffer.clear();
        let mut state = shared.lock();
        state.head = head;
        if buffer.capacity() <= KEEP_CAPACITY {
            state.spare.push(buffer);
        }
        drop(state);
        shared.room.notify_all();
    }
    Ok(totals)
}

fn worker(shared: &Shared, log: Log, first: u64, chunks: u64) {
    let mut reader = ChunkReader::new(log.source, log.length);
    loop {
        let (position, mut out) = {
            let mut state = shared.lock();
            loop {
                if state.stop || state.next == chunks {
                    return;
                }
                if state.next < state.head + state.slots.len() as u64 {
                    break;
                }
                state = shared.room.wait(state).unwrap_or_else(PoisonError::into_inner);
            }
            state.next += 1;
            (state.next - 1, state.spare.pop().unwrap_or_default())
        };
        let index = (first + position) % chunks;
        // A result that is already large waits here until everything before it is written and it was taken over.
        let mut hand_over = |out: &mut Vec<u8>| {
            let mut state = shared.lock();
            let place = (position % state.slots.len() as u64) as usize;
            state.slots[place] = Slot::Part(std::mem::take(out));
            shared.ready.notify_one();
            while matches!(state.slots[place], Slot::Part(_)) && !state.stop {
                state = shared.room.wait(state).unwrap_or_else(PoisonError::into_inner);
            }
            *out = state.spare.pop().unwrap_or_default();
            !state.stop
        };
        let Some(totals) = reader.chunk(index as u32, &mut out, &mut hand_over) else {
            return;
        };
        let mut state = shared.lock();
        let place = (position % state.slots.len() as u64) as usize;
        state.slots[place] = Slot::Last(out, totals);
        drop(state);
        shared.ready.notify_one();
    }
}

/// Reads and renders one chunk after the other; its buffers and tables are used again.
pub struct ChunkReader<'a> {
    log: Log<'a>,
    data: Vec<u8>,
    renderer: Renderer,
}

impl<'a> ChunkReader<'a> {
    /// `length` = the size of the log when it was opened.
    pub fn new(source: &'a dyn Source, length: u64) -> Self {
        ChunkReader { log: Log { source, length }, data: vec![0; CHUNK_SIZE], renderer: Renderer::new() }
    }

    /// Appends the frames of the chunk to `out`. `hand_over` is called when `out` is large: it takes the content and leaves an empty
    /// buffer, or returns false when nobody wants the rest. `None` = stopped that way.
    pub fn chunk(&mut self, index: u32, out: &mut Vec<u8>, hand_over: &mut dyn FnMut(&mut Vec<u8>) -> bool) -> Option<Totals> {
        let bad_chunk = |out: &mut Vec<u8>, first_id, last_id, code, text| {
            frames::problem(out, index, 0, first_id, last_id, code, text);
            Some(Totals { chunks_bad: 1, problems: 1, ..Totals::default() })
        };
        let size = self.log.size_of(index as u64);
        let got = match read_full(self.log.source, &mut self.data[..size], chunk_offset(index as u64)) {
            Ok(got) => got,
            Err(_) => return bad_chunk(out, 0, 0, Code::ChunkBad, "the chunk could not be read"),
        };
        if got < CHUNK_SIZE {
            let part = &self.data[..got];
            if got == size && part.iter().all(|&b| b == 0) {
                return Some(Totals::default());
            }
            let (first_id, last_id) = container::record_ids(part);
            let text = if got < size { "the file became shorter while it was read" } else { "the file ends inside the chunk" };
            return bad_chunk(out, first_id, last_id, Code::FileEndsEarly, text);
        }
        let (last_id, end) = match container::check_chunk(&self.data) {
            Chunk::Empty => return Some(Totals::default()),
            Chunk::Bad { first_id, last_id, reason } => return bad_chunk(out, first_id, last_id, Code::ChunkBad, reason),
            Chunk::Good { last_id, end } => (last_id, end),
        };

        let mut totals = Totals { chunks_used: 1, ..Totals::default() };
        self.renderer.start_chunk();
        let mut previous = container::record_ids(&self.data).0.saturating_sub(1);
        let mut at = CHUNK_HEADER_SIZE;
        while at < end {
            let record = match container::record_header(&self.data, at, end) {
                Ok(record) => record,
                Err(why) => {
                    // Where the next record starts is unknown: the rest of the chunk is lost.
                    let (first, last) = if previous < last_id { (previous + 1, last_id) } else { (0, 0) };
                    frames::problem(out, index, at as u32, first, last, Code::RecordHeaderBad, why);
                    totals.records_bad += 1;
                    totals.problems += 1;
                    break;
                }
            };
            let start = out.len();
            frames::begin_record(out, record.written, index, at as u32);
            let region = at + RECORD_HEADER_SIZE..at + record.size - 4;
            let rendered = self.renderer.record(&self.data, region, out).and_then(|id| match frames::end_record(out, start, id.unwrap_or(record.id)) {
                true => Ok(()),
                false => Err(crate::binxml::Stop::Limit("the record is too large")),
            });
            match rendered {
                Ok(()) => totals.records += 1,
                Err(stop) => {
                    out.truncate(start);
                    let (code, text) = stop.describe();
                    frames::problem(out, index, at as u32, record.id, record.id, code, text);
                    totals.records_bad += 1;
                    totals.problems += 1;
                }
            }
            previous = record.id;
            at += record.size;
            if out.len() >= PART_SIZE && at < end && !hand_over(out) {
                return None;
            }
        }
        Some(totals)
    }
}
