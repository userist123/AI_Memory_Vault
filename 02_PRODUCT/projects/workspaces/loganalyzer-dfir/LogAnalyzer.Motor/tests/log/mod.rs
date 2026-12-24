//! Writes small logs for the tests: file header, chunks with their tables and checksums, records, templates, values. Everything in them is
//! invented. And reads back what the engine sends, strictly: anything the contract does not allow fails the test.
#![allow(dead_code)]

use loganalyzer_motor::container::{CHUNK_HEADER_SIZE, CHUNK_SIZE, FILE_HEADER_SIZE};
use loganalyzer_motor::crc32::crc32;
use loganalyzer_motor::engine::{self, ChunkReader, Failure};
use loganalyzer_motor::frames::{self, Totals};
use std::collections::HashMap;

pub mod xml;

pub const NULL: u8 = 0x00;
pub const STRING: u8 = 0x01;
pub const ANSI: u8 = 0x02;
pub const INT8: u8 = 0x03;
pub const UINT8: u8 = 0x04;
pub const INT16: u8 = 0x05;
pub const UINT16: u8 = 0x06;
pub const INT32: u8 = 0x07;
pub const UINT32: u8 = 0x08;
pub const INT64: u8 = 0x09;
pub const UINT64: u8 = 0x0A;
pub const FLOAT: u8 = 0x0B;
pub const DOUBLE: u8 = 0x0C;
pub const BOOL: u8 = 0x0D;
pub const BINARY: u8 = 0x0E;
pub const GUID: u8 = 0x0F;
pub const SIZE_T: u8 = 0x10;
pub const FILETIME: u8 = 0x11;
pub const SYSTEMTIME: u8 = 0x12;
pub const SID: u8 = 0x13;
pub const HEX32: u8 = 0x14;
pub const HEX64: u8 = 0x15;
pub const EVT_HANDLE: u8 = 0x20;
pub const BINXML: u8 = 0x21;
pub const EVT_XML: u8 = 0x23;
pub const ARRAY: u8 = 0x80;

/// 2023-01-01T10:00:00.1234567Z
pub const TIME: u64 = 133_170_408_001_234_567;

pub type Value = (u8, Vec<u8>);

pub fn units(text: &str) -> Vec<u8> {
    text.encode_utf16().flat_map(u16::to_le_bytes).collect()
}

pub fn string(text: &str) -> Value {
    (STRING, units(text))
}

pub fn null() -> Value {
    (NULL, Vec::new())
}

/// `S-1-5-…`
pub fn sid(parts: &[u32]) -> Vec<u8> {
    let mut b = vec![1, parts.len() as u8, 0, 0, 0, 0, 0, 5];
    b.extend(parts.iter().flat_map(|p| p.to_le_bytes()));
    b
}

#[derive(Clone, Debug)]
pub enum Node {
    Element(Element),
    Text(String),
    /// Number of the value and its type as the template states it.
    Value(u16, u8),
    /// The same, left out when the value is null.
    Optional(u16, u8),
    Character(u16),
    Entity(String),
    Section(String),
    Instruction(String, String),
    Raw(Vec<u8>),
}

#[derive(Clone, Debug)]
pub struct Element {
    name: Vec<u16>,
    depends_on: u16,
    attributes: Vec<(Vec<u16>, Vec<Node>)>,
    content: Vec<Node>,
}

pub fn element(name: &str) -> Element {
    Element { name: name.encode_utf16().collect(), depends_on: 0xFFFF, attributes: Vec::new(), content: Vec::new() }
}

impl Element {
    pub fn attribute(self, name: &str, value: Node) -> Self {
        self.attribute_of(name, vec![value])
    }

    pub fn attribute_of(mut self, name: &str, parts: Vec<Node>) -> Self {
        self.attributes.push((name.encode_utf16().collect(), parts));
        self
    }

    pub fn with(mut self, node: Node) -> Self {
        self.content.push(node);
        self
    }

    pub fn child(self, element: Element) -> Self {
        self.with(Node::Element(element))
    }

    pub fn text(self, text: &str) -> Self {
        self.with(Node::Text(text.into()))
    }

    pub fn value(self, slot: u16, kind: u8) -> Self {
        self.with(Node::Optional(slot, kind))
    }

    pub fn depends_on(mut self, slot: u16) -> Self {
        self.depends_on = slot;
        self
    }
}

pub fn text(text: &str) -> Node {
    Node::Text(text.into())
}

/// Number of the first value after those of `System`.
pub const DATA: u16 = 9;

/// The template of an event as Windows writes it, `data` behind `System`.
pub fn event(data: Vec<Node>) -> Vec<Node> {
    let system = element("System")
        .child(element("Provider").attribute("Name", text("LogAnalyzer-Test")).attribute("Guid", text("{54849625-5478-4994-a5ba-3e3b0328c30d}")))
        .child(element("EventID").attribute("Qualifiers", Node::Optional(4, UINT16)).value(3, UINT16))
        .child(element("Level").value(0, UINT8))
        .child(element("Keywords").value(5, HEX64))
        .child(element("TimeCreated").attribute("SystemTime", Node::Optional(6, FILETIME)))
        .child(element("EventRecordID").value(2, UINT64))
        .child(element("Correlation").attribute("ActivityID", Node::Optional(1, GUID)))
        .child(element("Execution").attribute("ProcessID", Node::Optional(7, UINT32)).attribute("ThreadID", Node::Optional(8, UINT32)))
        .child(element("Channel").text("Test"))
        .child(element("Computer").text("LAB-PC"));
    let mut event = element("Event").attribute("xmlns", text("http://schemas.microsoft.com/win/2004/08/events/event")).child(system);
    event.content.extend(data);
    vec![Node::Element(event)]
}

/// The values of `System` for [`event`].
pub fn system(id: u64) -> Vec<Value> {
    vec![
        (UINT8, vec![4]),
        null(),
        (UINT64, id.to_le_bytes().to_vec()),
        (UINT16, 4624u16.to_le_bytes().to_vec()),
        null(),
        (HEX64, 0x8020_0000_0000_0000u64.to_le_bytes().to_vec()),
        (FILETIME, TIME.to_le_bytes().to_vec()),
        (UINT32, 4u32.to_le_bytes().to_vec()),
        (UINT32, 8u32.to_le_bytes().to_vec()),
    ]
}

/// What stands before the data in the XML of [`event`] with the values of [`system`].
pub fn before_data(id: u64) -> String {
    format!("<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='LogAnalyzer-Test' Guid='{{54849625-5478-4994-a5ba-3e3b0328c30d}}'/><EventID>4624</EventID><Level>4</Level><Keywords>0x8020000000000000</Keywords><TimeCreated SystemTime='2023-01-01T10:00:00.1234567Z'/><EventRecordID>{id}</EventRecordID><Correlation/><Execution ProcessID='4' ThreadID='8'/><Channel>Test</Channel><Computer>LAB-PC</Computer></System>")
}

pub fn data(name: &str, slot: u16, kind: u8) -> Node {
    Node::Element(element("Data").attribute("Name", text(name)).value(slot, kind))
}

pub struct Chunk {
    pub bytes: Vec<u8>,
    names: HashMap<Vec<u16>, u32>,
    templates: HashMap<u32, u32>,
    first_number: u64,
    count: u64,
    ids: (u64, u64),
    last_record: u32,
    pub flags: u32,
}

impl Chunk {
    /// `first_number` = number of its first record by the log's own count, from 1.
    pub fn new(first_number: u64) -> Self {
        Chunk { bytes: vec![0; CHUNK_HEADER_SIZE], names: HashMap::new(), templates: HashMap::new(), first_number, count: 0, ids: (u64::MAX, u64::MAX), last_record: 0, flags: 0 }
    }

    pub fn at(&self) -> usize {
        self.bytes.len()
    }

    pub fn put(&mut self, bytes: &[u8]) {
        self.bytes.extend_from_slice(bytes);
    }

    fn put32(&mut self, n: u32) {
        self.put(&n.to_le_bytes());
    }

    fn put16(&mut self, n: u16) {
        self.put(&n.to_le_bytes());
    }

    fn patch32(&mut self, at: usize, n: u32) {
        self.bytes[at..at + 4].copy_from_slice(&n.to_le_bytes());
    }

    /// A record whose binary XML is written by `write`; where it starts.
    pub fn record_with(&mut self, id: u64, write: impl FnOnce(&mut Self)) -> usize {
        let start = self.at();
        self.put32(0x2A2A);
        self.put32(0);
        self.put(&id.to_le_bytes());
        self.put(&TIME.to_le_bytes());
        write(self);
        while (self.at() + 4) % 8 != 0 {
            self.bytes.push(0);
        }
        let size = (self.at() + 4 - start) as u32;
        self.put32(size);
        self.patch32(start + 4, size);
        if self.count == 0 {
            self.ids.0 = id;
        }
        self.ids.1 = id;
        self.count += 1;
        self.last_record = start as u32;
        start
    }

    /// A record as Windows writes it: a template instance and its values. The same `template` number means the same template.
    pub fn record(&mut self, id: u64, template: u32, body: &[Node], values: &[Value]) -> usize {
        self.record_with(id, |c| {
            c.put(&[0x0F, 1, 1, 0]);
            c.instance(template, body, values);
        })
    }

    /// As [`Self::record`], with one more value behind the others: binary XML, written in its place by `write`.
    pub fn record_nested(&mut self, id: u64, template: u32, body: &[Node], values: &[Value], write: impl FnOnce(&mut Self)) -> usize {
        self.record_with(id, |c| {
            c.put(&[0x0F, 1, 1, 0]);
            c.instance(template, body, &[values, &[(BINXML, Vec::new())]].concat());
            let start = c.at();
            let size_at = start - values.iter().map(|v| v.1.len()).sum::<usize>() - 4;
            write(c);
            let size = (c.at() - start) as u16;
            c.bytes[size_at..size_at + 2].copy_from_slice(&size.to_le_bytes());
        })
    }

    /// An event whose data are `data`, with the values of `System` and then `values`.
    pub fn event(&mut self, id: u64, template: u32, data: Vec<Node>, values: &[Value]) -> usize {
        self.record(id, template, &event(data), &[system(id), values.to_vec()].concat())
    }

    pub fn instance(&mut self, template: u32, body: &[Node], values: &[Value]) {
        self.put(&[0x0C, 1]);
        self.put32(template);
        match self.templates.get(&template).copied() {
            Some(at) => self.put32(at),
            None => {
                let at = self.at() as u32 + 4;
                self.put32(at);
                self.templates.insert(template, at);
                let bucket = 384 + 4 * (template as usize % 32);
                let next = self.bytes[bucket..bucket + 4].to_vec();
                self.put(&next);
                self.patch32(bucket, at);
                self.put32(template);
                self.put(&[7; 12]);
                self.put32(0);
                let start = self.at();
                self.put(&[0x0F, 1, 1, 0]);
                for node in body {
                    self.node(node, true);
                }
                self.bytes.push(0);
                self.patch32(start - 4, (self.at() - start) as u32);
            }
        }
        self.values(values);
    }

    pub fn values(&mut self, values: &[Value]) {
        self.put32(values.len() as u32);
        for (kind, bytes) in values {
            self.put16(bytes.len() as u16);
            self.put(&[*kind, 0]);
        }
        for (_, bytes) in values {
            self.put(bytes);
        }
    }

    fn name(&mut self, name: &[u16]) {
        if let Some(at) = self.names.get(name) {
            return self.put32(*at);
        }
        let at = self.at() as u32 + 4;
        self.put32(at);
        self.names.insert(name.to_vec(), at);
        let hash = name.iter().fold(0u32, |h, u| h.wrapping_mul(65599).wrapping_add(*u as u32)) as u16;
        let bucket = 128 + 4 * (hash as usize % 64);
        let next = self.bytes[bucket..bucket + 4].to_vec();
        self.put(&next);
        self.patch32(bucket, at);
        self.put16(hash);
        self.put16(name.len() as u16);
        for unit in name {
            self.put16(*unit);
        }
        self.put16(0);
    }

    fn counted(&mut self, text: &str) {
        let bytes = units(text);
        self.put16((bytes.len() / 2) as u16);
        self.put(&bytes);
    }

    pub fn node(&mut self, node: &Node, in_template: bool) {
        match node {
            Node::Element(e) => self.element(e, in_template),
            Node::Text(text) => {
                self.put(&[0x05, STRING]);
                self.counted(text);
            }
            Node::Value(slot, kind) => {
                self.bytes.push(0x0D);
                self.put16(*slot);
                self.bytes.push(*kind);
            }
            Node::Optional(slot, kind) => {
                self.bytes.push(0x0E);
                self.put16(*slot);
                self.bytes.push(*kind);
            }
            Node::Character(unit) => {
                self.bytes.push(0x08);
                self.put16(*unit);
            }
            Node::Entity(name) => {
                self.bytes.push(0x09);
                self.name(&name.encode_utf16().collect::<Vec<_>>());
            }
            Node::Section(text) => {
                self.bytes.push(0x07);
                self.counted(text);
            }
            Node::Instruction(target, text) => {
                self.bytes.push(0x0A);
                self.name(&target.encode_utf16().collect::<Vec<_>>());
                self.bytes.push(0x0B);
                self.counted(text);
            }
            Node::Raw(bytes) => self.put(bytes),
        }
    }

    pub fn element(&mut self, e: &Element, in_template: bool) {
        self.bytes.push(if e.attributes.is_empty() { 0x01 } else { 0x41 });
        if in_template {
            self.put16(e.depends_on);
        }
        self.put32(0);
        let start = self.at();
        self.name(&e.name);
        if !e.attributes.is_empty() {
            self.put32(0);
            let list = self.at();
            for (i, (name, parts)) in e.attributes.iter().enumerate() {
                self.bytes.push(if i + 1 < e.attributes.len() { 0x46 } else { 0x06 });
                self.name(name);
                for part in parts {
                    self.node(part, in_template);
                }
            }
            self.patch32(list - 4, (self.at() - list) as u32);
        }
        if e.content.is_empty() {
            self.bytes.push(0x03);
        } else {
            self.bytes.push(0x02);
            for node in &e.content {
                self.node(node, in_template);
            }
            self.bytes.push(0x04);
        }
        self.patch32(start - 4, (self.at() - start) as u32);
    }

    /// The 64 KiB with their header and checksums.
    pub fn finish(mut self) -> Vec<u8> {
        let free = self.at() as u32;
        assert!(free as usize <= CHUNK_SIZE, "the records do not fit in a chunk: {free}");
        self.bytes[..8].copy_from_slice(b"ElfChnk\0");
        let numbers = if self.count == 0 { [u64::MAX, u64::MAX] } else { [self.first_number, self.first_number + self.count - 1] };
        for (at, n) in [(8, numbers[0]), (16, numbers[1]), (24, self.ids.0), (32, self.ids.1)] {
            self.bytes[at..at + 8].copy_from_slice(&n.to_le_bytes());
        }
        self.patch32(40, 128);
        self.patch32(44, self.last_record);
        self.patch32(48, free);
        self.patch32(120, self.flags);
        self.bytes.resize(CHUNK_SIZE, 0);
        seal(&mut self.bytes);
        self.bytes
    }
}

/// Writes both checksums of a chunk again (nothing when the free space pointer is impossible).
pub fn seal(chunk: &mut [u8]) {
    let free = u32::from_le_bytes(chunk[48..52].try_into().unwrap()) as usize;
    if let Some(records) = chunk.get(CHUNK_HEADER_SIZE..free) {
        let crc = crc32(&[records]);
        chunk[52..56].copy_from_slice(&crc.to_le_bytes());
    }
    seal_header(chunk);
}

pub fn seal_header(chunk: &mut [u8]) {
    let crc = crc32(&[&chunk[..120], &chunk[128..512]]);
    chunk[124..128].copy_from_slice(&crc.to_le_bytes());
}

/// A log of these chunks; the header names as many.
pub fn log(chunks: &[Vec<u8>]) -> Vec<u8> {
    let mut file = file_header(chunks.len() as u16);
    file.extend(chunks.iter().flatten());
    file
}

pub fn file_header(chunks: u16) -> Vec<u8> {
    let mut h = vec![0; FILE_HEADER_SIZE];
    h[..8].copy_from_slice(b"ElfFile\0");
    h[16..24].copy_from_slice(&(chunks as u64).saturating_sub(1).to_le_bytes());
    h[24..32].copy_from_slice(&1u64.to_le_bytes());
    h[32..36].copy_from_slice(&128u32.to_le_bytes());
    h[36..38].copy_from_slice(&1u16.to_le_bytes());
    h[38..40].copy_from_slice(&3u16.to_le_bytes());
    h[40..42].copy_from_slice(&4096u16.to_le_bytes());
    h[42..44].copy_from_slice(&chunks.to_le_bytes());
    let crc = crc32(&[&h[..120]]);
    h[124..128].copy_from_slice(&crc.to_le_bytes());
    h
}

/// A chunk with `records` small events; the first has the number and the id `first`.
pub fn simple(first: u64, records: u64) -> Vec<u8> {
    let mut chunk = Chunk::new(first);
    for id in first..first + records {
        chunk.event(id, 1, vec![Node::Element(element("EventData").with(data("n", DATA, STRING)))], &[string(&format!("event {id}"))]);
    }
    chunk.finish()
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Record {
    pub id: u64,
    pub written: u64,
    pub chunk: u32,
    pub offset: u32,
    pub xml: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Problem {
    pub chunk: u32,
    pub offset: u32,
    pub first: u64,
    pub last: u64,
    pub code: u8,
    pub text: String,
}

/// What the engine sent about a log.
#[derive(Debug, Default, PartialEq, Eq)]
pub struct Answer {
    pub records: Vec<Record>,
    pub problems: Vec<Problem>,
    /// Chunks used, chunks bad, records written, records bad, bytes; `None` = no end frame.
    pub end: Option<[u64; 5]>,
}

impl Answer {
    pub fn ids(&self) -> Vec<u64> {
        self.records.iter().map(|r| r.id).collect()
    }

    pub fn codes(&self) -> Vec<u8> {
        self.problems.iter().map(|p| p.code).collect()
    }
}

/// The frames of a stream without the eight bytes at its start. Checks what the contract says about every single one.
pub fn read_frames(mut stream: &[u8]) -> Answer {
    let mut answer = Answer::default();
    while !stream.is_empty() {
        assert!(answer.end.is_none(), "something follows the end frame");
        let length = u32::from_le_bytes(stream[..4].try_into().unwrap()) as usize;
        assert!((1..=frames::MAX_FRAME).contains(&length), "a frame of {length} bytes");
        let (frame, rest) = stream[4..].split_at(length);
        stream = rest;
        let body = &frame[1..];
        let u32_at = |at: usize| u32::from_le_bytes(body[at..at + 4].try_into().unwrap());
        let u64_at = |at: usize| u64::from_le_bytes(body[at..at + 8].try_into().unwrap());
        match frame[0] {
            frames::KIND_RECORD => {
                let xml = String::from_utf8(body[24..].to_vec()).expect("UTF-8");
                answer.records.push(Record { id: u64_at(0), written: u64_at(8), chunk: u32_at(16), offset: u32_at(20), xml });
            }
            frames::KIND_PROBLEM => {
                let text = String::from_utf8(body[25..].to_vec()).unwrap();
                assert!(text.len() <= 200 && text.bytes().all(|b| (0x20..0x7F).contains(&b)), "{text:?}");
                assert!((1..=5).contains(&body[24]) && u32_at(4) < CHUNK_SIZE as u32);
                answer.problems.push(Problem { chunk: u32_at(0), offset: u32_at(4), first: u64_at(8), last: u64_at(16), code: body[24], text });
            }
            frames::KIND_END => {
                assert_eq!(body.len(), 40);
                answer.end = Some([0, 8, 16, 24, 32].map(u64_at));
            }
            kind => panic!("a frame of the unknown kind {kind}"),
        }
    }
    answer
}

pub fn read_stream(stream: &[u8]) -> Answer {
    assert!(stream.starts_with(b"LAMOTOR1"), "the start of the stream");
    let answer = read_frames(&stream[8..]);
    if let Some([_, chunks_bad, records, records_bad, _]) = answer.end {
        assert_eq!(records, answer.records.len() as u64);
        assert!(answer.problems.len() as u64 >= chunks_bad + records_bad);
    }
    answer
}

pub fn run(file: &[u8], workers: usize) -> Result<(Answer, Totals), Failure> {
    let mut stream = Vec::new();
    let totals = engine::run(&file.to_vec(), file.len() as u64, &mut stream, workers)?;
    let answer = read_stream(&stream);
    assert_eq!(answer.end, Some([totals.chunks_used, totals.chunks_bad, totals.records, totals.records_bad, totals.bytes]));
    assert_eq!(answer.problems.len() as u64, totals.problems);
    assert_eq!(totals.bytes, file.len() as u64);
    Ok((answer, totals))
}

/// What the engine sends about a log that it accepts.
pub fn read(file: &[u8]) -> Answer {
    run(file, 3).expect("a log").0
}

/// The same for a single chunk, without threads.
pub fn read_chunk(chunk: &[u8]) -> Answer {
    let file = log(&[chunk.to_vec()]);
    let mut out = Vec::new();
    let totals = ChunkReader::new(&file, file.len() as u64).chunk(0, &mut out, &mut |_| true).unwrap();
    frames::end(&mut out, &totals);
    read_frames(&out)
}

/// The data (what stands behind `System`) of an event with these nodes and values, or the only problem.
pub fn data_xml(nodes: Vec<Node>, values: &[Value]) -> Result<String, Problem> {
    let mut chunk = Chunk::new(1);
    chunk.event(77, 1, nodes, values);
    let mut answer = read_chunk(&chunk.finish());
    assert_eq!(answer.records.len() + answer.problems.len(), 1, "{answer:?}");
    match answer.problems.pop() {
        Some(problem) => Err(problem),
        None => {
            let record = &answer.records[0];
            assert_eq!((record.id, record.written, record.chunk, record.offset), (77, TIME, 0, 512));
            xml::check(&record.xml).unwrap_or_else(|why| panic!("{why}: {}", record.xml));
            let start = before_data(77);
            Ok(record.xml.strip_prefix(&start).expect("System").strip_suffix("</Event>").unwrap().to_string())
        }
    }
}
