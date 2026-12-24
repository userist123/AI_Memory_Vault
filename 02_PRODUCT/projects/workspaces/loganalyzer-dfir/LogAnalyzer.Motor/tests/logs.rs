//! Whole logs: the order of the chunks, checksums, damaged and cut files.
mod log;

use log::*;
use loganalyzer_motor::container::CHUNK_SIZE;
use loganalyzer_motor::engine::Failure;

/// Chunks of three records each, numbered from `first` on.
fn chunks(first: u64, count: u64) -> Vec<Vec<u8>> {
    (0..count).map(|i| simple(first + 3 * i, 3)).collect()
}

fn empty() -> Vec<u8> {
    vec![0; CHUNK_SIZE]
}

fn text_of(answer: &Answer) -> Vec<String> {
    answer.records.iter().map(|r| r.xml.split("<Data Name='n'>").nth(1).unwrap().split('<').next().unwrap().to_string()).collect()
}

#[test]
fn records_come_in_the_order_of_the_log() {
    let answer = read(&log::log(&chunks(1, 5)));
    assert_eq!(answer.ids(), (1..=15).collect::<Vec<_>>());
    assert_eq!(text_of(&answer), (1..=15).map(|n| format!("event {n}")).collect::<Vec<_>>());
    assert_eq!(answer.records.iter().map(|r| r.chunk).collect::<Vec<_>>(), [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4]);
    assert_eq!((answer.codes(), answer.end), (vec![], Some([5, 0, 15, 0, 4096 + 5 * 65536])));
}

#[test]
fn a_full_log_that_went_on_over_its_oldest_chunks_starts_with_the_oldest() {
    for count in 1..=9u64 {
        for by in 0..count as usize {
            let mut all = chunks(100, count);
            all.rotate_left(by);
            let expected: Vec<u64> = (100..100 + 3 * count).collect();
            let answer = read(&log::log(&all));
            assert_eq!(answer.ids(), expected, "{count} chunks turned by {by}");
            // the number of the chunk in the file stays the physical one
            assert_eq!(answer.records[0].chunk as usize, (count as usize - by) % count as usize);

            // before the oldest chunk lies the one that was emptied to be used next, behind the log what was never used
            let mut emptied = Chunk::new(1).finish();
            emptied[8..16].fill(0xFF);
            seal(&mut emptied);
            let oldest = (count as usize - by) % count as usize;
            all.insert(oldest, emptied);
            all.extend([empty(), empty(), empty()]);
            let answer = read(&log::log(&all));
            assert_eq!((answer.ids(), answer.codes()), (expected, vec![]), "{count} chunks turned by {by}, with empty ones");
        }
    }
}

/// The header of a chunk made again as Windows leaves it on the chunk it will use next, over the records that stand in it.
fn prepared(mut chunk: Vec<u8>, next: u64) -> Vec<u8> {
    chunk[8..16].copy_from_slice(&next.to_le_bytes());
    chunk[16..40].fill(0xFF);
    chunk[48..52].copy_from_slice(&512u32.to_le_bytes());
    chunk[52..56].fill(0);
    seal_header(&mut chunk);
    chunk
}

/// What a header does not count is not given and is no problem of the reading: which of these records are the old ones of a log that went round and which were hidden is
/// said by the application's own check (`EvtxRepair.JudgeWhatIsLeft`), which has the whole file in view and agrees that the log counts none of them.
#[test]
fn records_behind_a_header_that_calls_its_chunk_empty_are_not_given() {
    for next in [1, 11, 1_000_000, u64::MAX] {
        let answer = read(&log::log(&[prepared(simple(1, 50), next)]));
        assert_eq!((answer.ids(), answer.codes(), answer.end), (vec![], vec![], Some([0, 0, 0, 0, 4096 + 65536])), "number {next}");
        // the other chunks are read whole, in their order
        let answer = read(&log::log(&[prepared(simple(1, 3), next), simple(4, 3), simple(7, 3)]));
        assert_eq!((answer.ids(), answer.codes()), ((4..=9).collect::<Vec<_>>(), vec![]), "number {next}");
    }
}

#[test]
fn a_damaged_chunk_is_named_and_the_others_keep_their_order() {
    for bad in 0..6 {
        for by in 0..6 {
            let mut all = chunks(1, 6);
            all[bad][600] ^= 1;
            all.rotate_left(by);
            let answer = read(&log::log(&all));
            let expected: Vec<u64> = (1..=18).filter(|n| (n - 1) / 3 != bad as u64).collect();
            assert_eq!(answer.ids(), expected, "chunk {bad} damaged, turned by {by}");
            let problem = &answer.problems[0];
            assert_eq!((problem.code, problem.chunk as usize, problem.offset, problem.first, problem.last), (1, (bad + 6 - by) % 6, 0, 3 * bad as u64 + 1, 3 * bad as u64 + 3));
            assert_eq!(answer.end.unwrap()[..4], [5, 1, 15, 0]);
            // the same with a header that says nothing any more
            let mut all = chunks(1, 6);
            all[bad][9] ^= 1;
            all.rotate_left(by);
            let answer = read(&log::log(&all));
            assert_eq!((answer.ids(), answer.codes()), (expected, vec![1]), "header of chunk {bad} damaged, turned by {by}");
            assert_eq!((answer.problems[0].first, answer.problems[0].last), (0, 0));
        }
    }
}

#[test]
fn every_part_of_a_chunk_that_a_checksum_covers() {
    // header, table of the names, table of the templates, a record, the last byte of the records
    let good = simple(1, 3);
    let free = u32::from_le_bytes(good[48..52].try_into().unwrap()) as usize;
    for at in [8, 40, 48, 119, 128, 383, 384, 511, 512, 600, free - 1] {
        let mut chunk = good.clone();
        chunk[at] ^= 0x80;
        let answer = read_chunk(&chunk);
        assert_eq!((answer.records.len(), answer.codes()), (0, vec![1]), "byte {at}");
    }
    // what lies behind the records is not covered, and not read
    let mut chunk = good.clone();
    chunk[free] ^= 0x80;
    chunk[CHUNK_SIZE - 1] = 1;
    assert_eq!(read_chunk(&chunk).ids(), [1, 2, 3]);
    // the signature is lost
    let mut chunk = good.clone();
    chunk[0] = 0;
    assert_eq!(read_chunk(&chunk).codes(), [1]);
    // a chunk that says it stores no checksums
    let mut chunk = Chunk::new(1);
    chunk.flags = 4;
    chunk.event(1, 1, vec![], &[]);
    let mut chunk = chunk.finish();
    chunk[52..56].fill(0xEE);
    chunk[124..128].fill(0xEE);
    assert_eq!(read_chunk(&chunk).ids(), [1]);
}

#[test]
fn a_log_without_records() {
    for file in [log::log(&[]), log::log(&[Chunk::new(1).finish()]), log::log(&[empty(), empty()])] {
        let answer = read(&file);
        assert_eq!((answer.records.len(), answer.problems.len(), answer.end), (0, 0, Some([0, 0, 0, 0, file.len() as u64])));
    }
}

#[test]
fn a_file_that_ends_early() {
    let whole = log::log(&chunks(1, 4));
    // inside a chunk; its header is there or not
    for (keep, ids) in [(100, (0, 0)), (511, (0, 0)), (512, (10, 12)), (60000, (10, 12)), (CHUNK_SIZE - 1, (10, 12))] {
        let answer = read(&whole[..4096 + 3 * CHUNK_SIZE + keep]);
        assert_eq!((answer.ids(), answer.codes()), ((1..=9).collect(), vec![5]), "{keep} bytes of the last chunk");
        assert_eq!((answer.problems[0].chunk, answer.problems[0].first, answer.problems[0].last), (3, ids.0, ids.1));
        assert_eq!(answer.end.unwrap()[..4], [3, 1, 9, 0]);
    }
    // between two chunks: only the header knows of the others
    let answer = read(&whole[..4096 + 2 * CHUNK_SIZE]);
    assert_eq!((answer.ids(), answer.codes(), answer.problems[0].chunk), ((1..=6).collect(), vec![5], 2));
    assert_eq!(answer.problems[0].text, "the file ends before chunk 3 of 4");
    assert_eq!(answer.end.unwrap()[..4], [2, 0, 6, 0]);
    // a header that is not intact says nothing
    let mut damaged = whole[..4096 + 2 * CHUNK_SIZE].to_vec();
    damaged[42] ^= 0x40;
    assert_eq!(read(&damaged).codes(), []);
    // zeros at the end are room that was never used
    let mut room = whole.clone();
    room.extend([0; 1000]);
    assert_eq!((read(&room).ids(), read(&room).codes()), ((1..=12).collect(), vec![]));
}

#[test]
fn what_is_not_a_log_is_refused_without_a_word_on_the_stream() {
    let good = log::log(&chunks(1, 1));
    let with = |at: usize, byte: u8| {
        let mut file = good.clone();
        file[at] = byte;
        file
    };
    let files = [vec![], b"ElfFile\0".to_vec(), good[..4095].to_vec(), with(0, b'X'), with(7, 1), with(32, 0), with(38, 2), with(41, 0), vec![0; 100_000], b"LfLe".repeat(3000)];
    for file in files {
        let mut stream = Vec::new();
        let result = loganalyzer_motor::engine::run(&file, file.len() as u64, &mut stream, 2);
        assert!(matches!(result, Err(Failure::NotALog(_))) && stream.is_empty(), "{result:?}");
    }
}

#[test]
fn a_damaged_record_header_costs_the_rest_of_its_chunk() {
    let good = simple(10, 5);
    let third = {
        let answer = read_chunk(&good);
        answer.records[2].offset as usize
    };
    let size = u32::from_le_bytes(good[third + 4..third + 8].try_into().unwrap());
    for (at, bytes) in [(third, 0u32), (third + 4, 0), (third + 4, 27), (third + 4, size + 8), (third + 4, u32::MAX), (third + size as usize - 4, size + 1)] {
        let mut chunk = good.clone();
        chunk[at..at + 4].copy_from_slice(&bytes.to_le_bytes());
        seal(&mut chunk);
        let answer = read_chunk(&chunk);
        assert_eq!((answer.ids(), answer.codes()), (vec![10, 11], vec![2]), "{bytes:#x} at {at}");
        assert_eq!((answer.problems[0].offset as usize, answer.problems[0].first, answer.problems[0].last), (third, 12, 14));
        assert_eq!(answer.end.unwrap()[..4], [1, 0, 2, 1]);
    }
    // a damaged value costs one record only
    let mut chunk = good.clone();
    chunk[third + 24] = 0x3F;
    seal(&mut chunk);
    let answer = read_chunk(&chunk);
    assert_eq!((answer.ids(), answer.codes(), answer.problems[0].first, answer.problems[0].last), (vec![10, 11, 13, 14], vec![3], 12, 12));
}

#[test]
fn any_number_of_threads_gives_the_same_stream() {
    // records of very different size, so that the results of the chunks are ready out of order
    let mut all: Vec<Vec<u8>> = (0..40u64)
        .map(|i| {
            let mut chunk = Chunk::new(1 + 10 * i);
            for id in 1 + 10 * i..=10 + 10 * i {
                chunk.event(id, 1, vec![data("v", DATA, STRING)], &[string(&"ab<".repeat(((i * 7919) % 1500) as usize / 2))]);
            }
            chunk.finish()
        })
        .collect();
    all[7][700] ^= 1;
    all.rotate_left(13);
    let file = log::log(&all);
    let stream = |workers: usize| {
        let mut out = Vec::new();
        loganalyzer_motor::engine::run(&file, file.len() as u64, &mut out, workers).unwrap();
        out
    };
    let one = stream(1);
    let answer = read_stream(&one);
    assert_eq!((answer.ids(), answer.codes()), ((1..=400).filter(|n| (n - 1) / 10 != 7).collect(), vec![1]));
    for workers in [0, 2, 3, 4, 8, 100] {
        assert!(stream(workers) == one, "{workers} threads");
    }
}
