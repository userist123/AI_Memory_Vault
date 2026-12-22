//! The output stream, version 1 (README.md, "Contract"): little-endian, `LAMOTOR1`, then frames `u32 length, u8 kind, body`.

pub const MAGIC: &[u8; 8] = b"LAMOTOR1";
pub const STREAM_VERSION: u32 = 1;
/// Largest value of the length field (kind and body).
pub const MAX_FRAME: usize = 16 * 1024 * 1024;

pub const KIND_RECORD: u8 = 1;
pub const KIND_PROBLEM: u8 = 2;
pub const KIND_END: u8 = 255;

/// Bytes of a record frame before its XML, the length field included.
pub const RECORD_PREFIX: usize = 4 + 1 + 8 + 8 + 4 + 4;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum Code {
    ChunkBad = 1,
    RecordHeaderBad = 2,
    BinXmlBad = 3,
    Limit = 4,
    FileEndsEarly = 5,
}

/// Starts a record frame; [`end_record`] writes its length and the number of the event once the XML is behind it.
pub fn begin_record(out: &mut Vec<u8>, written: u64, chunk: u32, offset: u32) {
    out.extend_from_slice(&[0; 4]);
    out.push(KIND_RECORD);
    out.extend_from_slice(&[0; 8]);
    out.extend_from_slice(&written.to_le_bytes());
    out.extend_from_slice(&chunk.to_le_bytes());
    out.extend_from_slice(&offset.to_le_bytes());
}

/// `start` = where [`begin_record`] began; `id` = the EventRecordID that the XML states. In an exported log it is not the number in the
/// record header: the export numbers its records again, while the XML (and `EventRecord.RecordId` on Windows) keeps the number of the
/// station's log. False when the frame would be longer than the contract allows (nothing is changed then).
#[must_use]
pub fn end_record(out: &mut [u8], start: usize, id: u64) -> bool {
    let length = out.len() - start - 4;
    if length > MAX_FRAME {
        return false;
    }
    out[start..start + 4].copy_from_slice(&(length as u32).to_le_bytes());
    out[start + 5..start + 13].copy_from_slice(&id.to_le_bytes());
    true
}

/// `text`: short, ASCII, never taken from the log.
pub fn problem(out: &mut Vec<u8>, chunk: u32, offset: u32, first_id: u64, last_id: u64, code: Code, text: &str) {
    debug_assert!(text.is_ascii() && text.len() < 200);
    out.extend_from_slice(&((1 + 4 + 4 + 8 + 8 + 1 + text.len()) as u32).to_le_bytes());
    out.push(KIND_PROBLEM);
    out.extend_from_slice(&chunk.to_le_bytes());
    out.extend_from_slice(&offset.to_le_bytes());
    out.extend_from_slice(&first_id.to_le_bytes());
    out.extend_from_slice(&last_id.to_le_bytes());
    out.push(code as u8);
    out.extend_from_slice(text.as_bytes());
}

/// What the end frame says about the whole run.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Totals {
    /// Chunks with records that passed the checks and were read to their end, or to a damaged record header.
    pub chunks_used: u64,
    /// Chunks of the file that were not read at all.
    pub chunks_bad: u64,
    pub records: u64,
    /// Records that were not written, each named by a problem frame. What follows a damaged record header counts as one.
    pub records_bad: u64,
    pub bytes: u64,
    /// Problem frames written. Not in the end frame: they are in the stream, and decide the exit code.
    pub problems: u64,
}

impl Totals {
    pub fn add(&mut self, other: &Totals) {
        self.chunks_used += other.chunks_used;
        self.chunks_bad += other.chunks_bad;
        self.records += other.records;
        self.records_bad += other.records_bad;
        self.bytes += other.bytes;
        self.problems += other.problems;
    }
}

pub fn end(out: &mut Vec<u8>, totals: &Totals) {
    out.extend_from_slice(&(1 + 5 * 8u32).to_le_bytes());
    out.push(KIND_END);
    for n in [totals.chunks_used, totals.chunks_bad, totals.records, totals.records_bad, totals.bytes] {
        out.extend_from_slice(&n.to_le_bytes());
    }
}
