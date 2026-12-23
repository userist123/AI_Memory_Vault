//! The container: file header, 64 KiB chunks, their checksums, the logical order of the chunks and the record headers.
//! The rules for a chunk are those of the application's own check (`LogAnalyzer.Dfir.Core/IO/EvtxRepair.cs`), plus two things a real
//! Windows does: a chunk without records has nothing to check, and a chunk that says it carries no checksums (flag 4) is read.
//! Whole records behind the free space pointer are not counted by the log and are not given. Whether they are left from the time before a full
//! log went round, or were hidden, is said by that check alone: it needs the whole file, and it runs before the engine is started.

use crate::crc32::crc32;
use std::io;

pub const FILE_HEADER_SIZE: usize = 4096;
pub const CHUNK_SIZE: usize = 65536;
pub const CHUNK_HEADER_SIZE: usize = 512;
/// Header (24 bytes) and the copy of the size at the end (4 bytes).
pub const RECORD_MIN_SIZE: usize = 28;
pub const RECORD_HEADER_SIZE: usize = 24;

const FILE_MAGIC: &[u8; 8] = b"ElfFile\0";
const CHUNK_MAGIC: &[u8; 8] = b"ElfChnk\0";
const RECORD_MAGIC: u32 = 0x0000_2A2A;
/// The chunk says that it stores no checksums; Windows Server 2025 reads such a chunk (seen on a published sample log).
const FLAG_NO_CHECKSUMS: u32 = 4;

/// An open file (or a buffer, in the tests) that can be read at any offset from several threads.
pub trait Source: Sync {
    /// As `std::os::unix::fs::FileExt::read_at`: may read less than asked; 0 at the end.
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize>;
}

impl Source for std::fs::File {
    #[cfg(unix)]
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
        std::os::unix::fs::FileExt::read_at(self, buf, offset)
    }

    #[cfg(windows)]
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
        std::os::windows::fs::FileExt::seek_read(self, buf, offset)
    }
}

impl Source for Vec<u8> {
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
        let rest = usize::try_from(offset).ok().and_then(|o| self.get(o..)).unwrap_or(&[]);
        let n = rest.len().min(buf.len());
        buf[..n].copy_from_slice(&rest[..n]);
        Ok(n)
    }
}

/// Reads until `buf` is full or the file ends; the number of bytes read.
pub fn read_full(source: &dyn Source, buf: &mut [u8], offset: u64) -> io::Result<usize> {
    let mut got = 0;
    while got < buf.len() {
        match source.read_at(&mut buf[got..], offset.saturating_add(got as u64)) {
            Ok(0) => break,
            Ok(n) => got += n.min(buf.len() - got),
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(e),
        }
    }
    Ok(got)
}

pub fn u16_at(d: &[u8], at: usize) -> Option<u16> {
    d.get(at..)?.first_chunk().map(|b| u16::from_le_bytes(*b))
}

pub fn u32_at(d: &[u8], at: usize) -> Option<u32> {
    d.get(at..)?.first_chunk().map(|b| u32::from_le_bytes(*b))
}

pub fn u64_at(d: &[u8], at: usize) -> Option<u64> {
    d.get(at..)?.first_chunk().map(|b| u64::from_le_bytes(*b))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct FileHeader {
    /// Number of chunks the header names, modulo 65536; `None` when the checksum of the header does not match.
    pub chunk_count: Option<u16>,
}

/// The file header, or why this is not a Windows event log (exit code 3).
pub fn file_header(d: &[u8]) -> Result<FileHeader, &'static str> {
    if d.len() < FILE_HEADER_SIZE {
        return Err("the file is shorter than the header of an event log");
    }
    if !d.starts_with(FILE_MAGIC) {
        return Err("the signature of an event log is missing");
    }
    let header_size = u32_at(d, 32);
    let major = u16_at(d, 38);
    let block_size = u16_at(d, 40);
    if header_size != Some(128) || major != Some(3) || block_size != Some(FILE_HEADER_SIZE as u16) {
        return Err("the header of the event log is impossible");
    }
    let intact = u32_at(d, 124) == Some(crc32(&[&d[..120]]));
    Ok(FileHeader { chunk_count: u16_at(d, 42).filter(|_| intact) })
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Chunk {
    /// Never used, or its header counts no records: nothing to read. What may stand behind such a header is named by the application's check.
    Empty,
    /// The checks passed: records between the header and `end`, up to the record `last_id`.
    Good { last_id: u64, end: usize },
    /// Refused; the record ids come from an intact header, otherwise 0.
    Bad { first_id: u64, last_id: u64, reason: &'static str },
}

/// The number of the oldest record in a chunk, by the log's own count (which never restarts inside a file, while the ids do in a log
/// exported from several channels).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Number {
    Known(u64),
    /// Emptied to be used next.
    None,
    /// Only zeros: the log never reached this place, so nothing behind it was used either.
    Unused,
    Damaged,
}

/// `head` = the first 512 bytes of the chunk; fewer count as damaged.
pub fn first_record_number(head: &[u8]) -> Number {
    if head.len() == CHUNK_HEADER_SIZE && head.iter().all(|&b| b == 0) {
        return Number::Unused;
    }
    match u64_at(head, 8) {
        Some(number) if head.starts_with(CHUNK_MAGIC) && header_intact(head) == Some(true) => match number {
            0 | u64::MAX => Number::None,
            _ => Number::Known(number),
        },
        _ => Number::Damaged,
    }
}

fn header_intact(head: &[u8]) -> Option<bool> {
    if u32_at(head, 120)? & FLAG_NO_CHECKSUMS != 0 {
        return Some(true);
    }
    Some(u32_at(head, 124)? == crc32(&[head.get(..120)?, head.get(128..CHUNK_HEADER_SIZE)?]))
}

/// First and last record id of a chunk, 0 when its header is not intact or names none. `head` may be shorter than the header.
pub fn record_ids(head: &[u8]) -> (u64, u64) {
    let known = |at| u64_at(head, at).filter(|&id| id != u64::MAX).unwrap_or(0);
    if head.starts_with(CHUNK_MAGIC) && header_intact(head) == Some(true) { (known(24), known(32)) } else { (0, 0) }
}

/// Checks a whole chunk (exactly 65536 bytes).
pub fn check_chunk(c: &[u8]) -> Chunk {
    let bad = |reason| Chunk::Bad { first_id: 0, last_id: 0, reason };
    if !c.starts_with(CHUNK_MAGIC) {
        return if c.iter().all(|&b| b == 0) { Chunk::Empty } else { bad("the signature of the chunk is missing") };
    }
    if header_intact(c) != Some(true) {
        return bad("the checksum of the chunk header does not match");
    }
    let (Some(free), Some(records_crc), Some(flags)) = (u32_at(c, 48), u32_at(c, 52), u32_at(c, 120)) else {
        return bad("the chunk is too short");
    };
    let (first_id, last_id) = record_ids(c);
    let bad = |reason| Chunk::Bad { first_id, last_id, reason };
    let end = free as usize;
    if end == CHUNK_HEADER_SIZE {
        return Chunk::Empty;
    }
    let Some(records) = c.get(CHUNK_HEADER_SIZE..end) else {
        return bad("the free space pointer of the chunk is impossible");
    };
    if flags & FLAG_NO_CHECKSUMS == 0 && crc32(&[records]) != records_crc {
        return bad("the checksum of the records does not match");
    }
    Chunk::Good { last_id, end }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct RecordHeader {
    pub size: usize,
    pub id: u64,
    /// FILETIME.
    pub written: u64,
}

/// The header of the record at `at`; `end` = where the records of the chunk end.
pub fn record_header(c: &[u8], at: usize, end: usize) -> Result<RecordHeader, &'static str> {
    let area = c.get(at..end).unwrap_or(&[]);
    if area.len() < RECORD_MIN_SIZE {
        return Err("too few bytes left for a record");
    }
    if u32_at(area, 0) != Some(RECORD_MAGIC) {
        return Err("the signature of the record is missing");
    }
    let (Some(size), Some(id), Some(written)) = (u32_at(area, 4), u64_at(area, 8), u64_at(area, 16)) else {
        return Err("too few bytes left for a record");
    };
    let size = size as usize;
    if size < RECORD_MIN_SIZE || size > area.len() {
        return Err("the size of the record is impossible");
    }
    if u32_at(area, size - 4) != Some(size as u32) {
        return Err("the two sizes of the record differ");
    }
    Ok(RecordHeader { size, id, written })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_short_or_foreign_file_is_not_a_log() {
        assert!(file_header(&[]).is_err());
        assert!(file_header(&vec![0; 5000]).is_err());
        let mut d = vec![0; 4096];
        d[..8].copy_from_slice(FILE_MAGIC);
        assert_eq!(file_header(&d), Err("the header of the event log is impossible"));
        assert!(file_header(&d[..100]).is_err());
    }

    #[test]
    fn a_chunk_of_zeros_is_empty_and_other_bytes_are_damage() {
        assert_eq!(check_chunk(&[0; CHUNK_SIZE]), Chunk::Empty);
        let mut c = vec![0; CHUNK_SIZE];
        c[CHUNK_SIZE - 1] = 1;
        assert!(matches!(check_chunk(&c), Chunk::Bad { first_id: 0, last_id: 0, .. }));
    }

    #[test]
    fn record_header_limits() {
        let mut c = vec![0u8; 100];
        c[..4].copy_from_slice(&RECORD_MAGIC.to_le_bytes());
        for (size, copy, ok) in [(28u32, 28u32, true), (27, 27, false), (0, 0, false), (100, 100, true), (101, 101, false), (u32::MAX, 0, false), (40, 39, false)] {
            c[4..8].copy_from_slice(&size.to_le_bytes());
            if let Some(at) = (size as usize).checked_sub(4).filter(|a| a + 4 <= 100) {
                c[at..at + 4].copy_from_slice(&copy.to_le_bytes());
            }
            c[4..8].copy_from_slice(&size.to_le_bytes());
            assert_eq!(record_header(&c, 0, 100).is_ok(), ok, "size {size}, copy {copy}");
        }
        assert!(record_header(&c, 80, 100).is_err());
        assert!(record_header(&c, 200, 100).is_err());
        assert!(record_header(&c, 0, 1000).is_err());
    }
}
