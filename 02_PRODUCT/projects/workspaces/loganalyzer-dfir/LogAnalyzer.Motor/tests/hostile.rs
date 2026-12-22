//! The threat model, line by line (README.md lists it with these tests): a log comes from a station that may be compromised, so every number in it
//! can lie. Whatever it says: no panic, no hang, bounded output and memory, and the records beside a hostile one are read.
mod log;

use log::*;
use loganalyzer_motor::binxml::{MAX_CHUNK_XML, MAX_RECORD_XML};
use loganalyzer_motor::container::{CHUNK_SIZE, Source};
use loganalyzer_motor::engine::{self, ChunkReader, Failure};
use std::io::{self, Write};
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

const HEADER: [u8; 4] = [0x0F, 1, 1, 0];

/// A hostile record (number 2) between two good ones: the good ones are read, the hostile one is one problem.
fn hostile(write: impl FnOnce(&mut Chunk)) -> Problem {
    let mut chunk = Chunk::new(1);
    chunk.event(1, 1, vec![], &[]);
    let offset = chunk.record_with(2, write);
    chunk.event(3, 1, vec![], &[]);
    let answer = read_chunk(&chunk.finish());
    assert_eq!((answer.ids(), answer.problems.len()), (vec![1, 3], 1), "{:?}", answer.problems);
    let problem = answer.problems[0].clone();
    assert_eq!((problem.offset as usize, problem.first, problem.last), (offset, 2, 2));
    problem
}

/// An instance of a template that was defined at `definition`.
fn instance(definition: u32, values: &[Value]) -> Vec<u8> {
    let mut b = vec![0x0C, 1, 9, 9, 9, 9];
    b.extend(definition.to_le_bytes());
    b.extend((values.len() as u32).to_le_bytes());
    for (kind, bytes) in values {
        b.extend((bytes.len() as u16).to_le_bytes());
        b.extend([*kind, 0]);
    }
    b.extend(values.iter().flat_map(|v| &v.1));
    b
}

#[test]
fn sizes_counts_and_offsets_that_lie() {
    let big = [0, 4, 511, 65_500, 65_535, 65_536, 0x7FFF_FFFF, 0x8000_0000, u32::MAX - 23, u32::MAX - 3, u32::MAX];
    // where the template is
    for at in big {
        assert_eq!(hostile(|c| c.put(&[&HEADER[..], &instance(at, &[])].concat())).code, 3, "template at {at:#x}");
    }
    // how long the template is; how many values there are; how long a value is
    let record = |c: &mut Chunk, size: Option<u32>, count: Option<u32>, value: Option<u16>| {
        let start = c.at();
        c.put(&HEADER);
        c.instance(2, &[Node::Element(element("A").value(0, STRING))], &[string("x")]);
        let end = c.at();
        if let Some(size) = size {
            c.bytes[start + 34..start + 38].copy_from_slice(&size.to_le_bytes());
        }
        if let Some(count) = count {
            c.bytes[end - 10..end - 6].copy_from_slice(&count.to_le_bytes());
        }
        if let Some(value) = value {
            c.bytes[end - 6..end - 4].copy_from_slice(&value.to_le_bytes());
        }
    };
    let mut chunk = Chunk::new(1);
    chunk.record_with(1, |c| record(c, None, None, None));
    assert_eq!(read_chunk(&chunk.finish()).records[0].xml, "<A>x</A>");
    for size in [0, 1, 5, 30, 65_000, 65_536, 0x7FFF_FFFF, u32::MAX - 100, u32::MAX] {
        assert_eq!(hostile(|c| record(c, Some(size), None, None)).code, 3, "a template of {size} bytes");
    }
    for count in [0, 40, 65_535, 0x3FFF_FFFF, 0x4000_0000, 0x4000_0001, u32::MAX] {
        assert_eq!(hostile(|c| record(c, None, Some(count), None)).code, 3, "{count} values");
    }
    for size in [1, 50, 60_000, u16::MAX] {
        assert_eq!(hostile(|c| record(c, None, None, Some(size))).code, 3, "a value of {size} bytes");
    }
    // where a name is and how long it is, how long a text is
    let start_tag = |name: u32| [&HEADER[..], &[0x01, 0, 0, 0, 0], &name.to_le_bytes(), &[3, 0]].concat();
    for at in [65_529, 65_535, 65_536, 0x7FFF_FFFF, u32::MAX - 7, u32::MAX - 3, u32::MAX] {
        assert_eq!(hostile(|c| c.put(&start_tag(at))).code, 3, "a name at {at:#x}");
    }
    for count in [32_000u16, u16::MAX] {
        let long = |c: &mut Chunk| {
            let at = c.at() as u32 + 13;
            c.put(&[&HEADER[..], &[0x01, 0, 0, 0, 0], &at.to_le_bytes(), &[0; 6], &count.to_le_bytes(), &units("ab"), &[0, 0, 3]].concat());
        };
        assert_eq!(hostile(long).code, 3, "a name of {count} characters");
        let text = |c: &mut Chunk| {
            c.element(&element("A").with(Node::Raw([&[5, 1], &count.to_le_bytes()[..], &units("ab")].concat())), false);
        };
        assert_eq!(hostile(text).code, 3, "a text of {count} characters");
    }
    // a record that ends in the middle of anything
    let mut whole = Chunk::new(1);
    whole.record(1, 1, &event(vec![data("n", DATA, STRING)]), &[system(1), vec![string("text")]].concat());
    let whole = whole.finish();
    let size = u32::from_le_bytes(whole[516..520].try_into().unwrap());
    for cut in (32..size).step_by(4) {
        let mut chunk = whole.clone();
        chunk[516..520].copy_from_slice(&cut.to_le_bytes());
        let end = 512 + cut as usize;
        chunk[end - 4..end].copy_from_slice(&cut.to_le_bytes());
        chunk[48..52].copy_from_slice(&(end as u32).to_le_bytes());
        seal(&mut chunk);
        let answer = read_chunk(&chunk);
        // only the padding may be missing without harm
        assert!(answer.codes() == [3] || cut + 12 > size && answer.ids() == [1], "cut to {cut} of {size}: {answer:?}");
    }
}

#[test]
fn sizes_and_tables_that_are_not_needed_cannot_mislead() {
    // the tables of the names and templates, and the links from one entry to the next, point at themselves or anywhere
    let mut chunk = Chunk::new(1);
    chunk.event(1, 1, vec![data("n", DATA, STRING)], &[string("one")]);
    chunk.event(2, 1, vec![data("n", DATA, STRING)], &[string("two")]);
    let good = chunk.finish();
    let expected = read_chunk(&good);
    let definition = u32::from_le_bytes(good[384 + 4..384 + 8].try_into().unwrap());
    for link in [definition, 0, 1, 512, 65_535, u32::MAX] {
        let mut chunk = good.clone();
        chunk[128..512].as_chunks_mut::<4>().0.fill(link.to_le_bytes());
        chunk[definition as usize..definition as usize + 4].copy_from_slice(&link.to_le_bytes());
        seal(&mut chunk);
        assert_eq!(read_chunk(&chunk), expected);
    }
}

#[test]
fn a_template_that_contains_itself() {
    // directly: an instance is not allowed in a template
    let inside = |c: &mut Chunk| {
        let at = c.at() as u32 + 4 + 10;
        c.put(&HEADER);
        c.instance(2, &[Node::Element(element("A").with(Node::Raw(instance(at, &[]))))], &[]);
    };
    assert_eq!(hostile(inside).code, 3);
    // through its value: `<A>value</A>`, where the value is an instance of the same template with a value …
    let nested = |levels: usize| {
        move |c: &mut Chunk| {
            let definition = c.at() as u32 + 4 + 10;
            let mut value = string("x");
            for _ in 1..levels {
                value = (BINXML, [&HEADER[..], &instance(definition, &[value])].concat());
            }
            c.put(&HEADER);
            c.instance(2, &[Node::Element(element("A").value(0, STRING))], &[value]);
        }
    };
    let mut chunk = Chunk::new(1);
    chunk.record_with(1, nested(64));
    assert_eq!(read_chunk(&chunk.finish()).records[0].xml, format!("{}x{}", "<A>".repeat(64), "</A>".repeat(64)));
    for levels in [65, 100, 1000] {
        assert_eq!(hostile(nested(levels)).code, 4, "{levels} levels");
    }
}

#[test]
fn nesting_as_deep_as_a_chunk_allows() {
    // 64 KiB hold about 5,000 elements inside each other in a template and 6,000 without one: 10,000 do not fit
    for (levels, in_template) in [(64, true), (64, false), (65, true), (65, false), (4_500, true), (5_500, false)] {
        let mut chunk = Chunk::new(1);
        chunk.record_with(1, |c| {
            c.put(&HEADER);
            let name = c.at() as u32;
            if in_template {
                // the name lies in the template, before its elements
                c.put(&[0x0C, 1, 9, 9, 9, 9]);
                let definition = c.at() as u32 + 4;
                c.put(&definition.to_le_bytes());
                c.put(&[0; 20]);
                let size = 4 + levels * 13 + 1 + 12;
                c.put(&(size as u32).to_le_bytes());
                c.put(&HEADER);
            }
            for level in 0..levels {
                c.put(if in_template { &[1, 0xFF, 0xFF, 0, 0, 0, 0] } else { &[1, 0, 0, 0, 0] });
                let first = if in_template { name + 34 + 4 + 11 } else { name + 9 };
                c.put(&first.to_le_bytes());
                if level == 0 {
                    c.put(&[0, 0, 0, 0, 0, 0, 1, 0, b'A', 0, 0, 0]);
                }
                c.put(&[2]);
            }
            c.put(&vec![4; levels]);
            c.put(&[0]);
            if in_template {
                c.put(&[0; 4]);
            }
        });
        let answer = read_chunk(&chunk.finish());
        if levels <= 64 {
            assert_eq!(answer.records.len(), 1, "{levels} {in_template} {:?}", answer.problems);
            assert_eq!(answer.records[0].xml, "<A>".repeat(levels) + &"</A>".repeat(levels));
        } else {
            assert_eq!((answer.records.len(), answer.codes()), (0, vec![4]), "{levels} {in_template} {:?}", answer.problems);
        }
    }
}

#[test]
fn as_many_values_and_items_as_a_record_can_name() {
    // 15,000 values without bytes, and the last of them is used
    let mut chunk = Chunk::new(1);
    let mut values = vec![(NULL, vec![]); 15_000];
    values.push(string("last"));
    chunk.record(1, 1, &[Node::Element(element("A").value(15_000, STRING))], &values);
    assert_eq!(read_chunk(&chunk.finish()).records[0].xml, "<A>last</A>");
    // an array of 30,000 texts without a character
    let mut chunk = Chunk::new(1);
    chunk.record(1, 1, &[Node::Element(element("A").child(element("D").value(0, STRING)))], &[(STRING | ARRAY, vec![0; 60_000])]);
    let answer = read_chunk(&chunk.finish());
    assert_eq!(answer.records[0].xml, format!("<A>{}</A>", "<D></D>".repeat(30_000)));
    // an array of security identifiers that take no part, and of a type without a size
    for (kind, bytes) in [(SID, vec![0; 6000]), (SID, vec![1; 9]), (0x7F, vec![0; 6000]), (NULL, vec![0; 6000])] {
        assert_eq!(hostile(|c| {
            c.put(&HEADER);
            c.instance(2, &[Node::Element(element("A").value(0, kind))], &[(kind | ARRAY, bytes)]);
        }).code, 3, "type {kind:#x}");
    }
}

/// Reads a chunk of hostile records and measures it.
fn bounded(chunk: Vec<u8>, most: Duration) -> Answer {
    let file = log::log(&[chunk]);
    let mut largest = 0;
    let mut all = Vec::new();
    let mut hand_over = |out: &mut Vec<u8>| {
        largest = largest.max(out.capacity());
        all.append(out);
        *out = Vec::new();
        true
    };
    let start = Instant::now();
    let mut out = Vec::new();
    let totals = ChunkReader::new(&file, file.len() as u64).chunk(0, &mut out, &mut hand_over).unwrap();
    let took = start.elapsed();
    hand_over(&mut out);
    assert!(took < most, "it took {took:?}");
    assert!(largest <= MAX_RECORD_XML + 2 * 1024 * 1024, "a buffer of {largest} bytes");
    assert!(all.len() <= MAX_CHUNK_XML + 128 * CHUNK_SIZE / 28, "{} bytes from one chunk", all.len());
    let answer = read_frames(&all);
    assert_eq!((answer.records.len() as u64, answer.problems.len() as u64), (totals.records, totals.problems));
    answer
}

const PATIENCE: Duration = Duration::from_secs(if cfg!(debug_assertions) { 60 } else { 5 });

#[test]
fn a_small_record_that_would_grow_to_gigabytes() {
    let long = string(&"&".repeat(15_000));
    // 2,000 places for the same long text: 180 MB
    let places = |slot: u16, n: usize| (0..n).fold(element("A"), |e, _| e.value(slot, STRING));
    let mut chunk = Chunk::new(1);
    chunk.record(1, 1, &[Node::Element(places(0, 2_000))], &[long.clone()]);
    assert_eq!(bounded(chunk.finish(), PATIENCE).codes(), [4]);
    // the same with attributes that an array repeats: 200 x 10,000 x 15,000 characters
    let mut repeated = element("D");
    for n in 0..200 {
        repeated = repeated.attribute(&format!("a{n}"), Node::Value(0, STRING));
    }
    let mut chunk = Chunk::new(1);
    chunk.record(1, 1, &[Node::Element(element("A").child(repeated.value(1, UINT8)))], &[long.clone(), (UINT8 | ARRAY, vec![1; 10_000])]);
    assert_eq!(bounded(chunk.finish(), PATIENCE).codes(), [4]);
    // values that name values that name values, 1,000 times each, and in the end nothing at all: 10^9 steps without a character
    let mut chunk = Chunk::new(1);
    let body = [Node::Element(places(0, 1_000))];
    let definition = chunk.at() as u32 + 24 + 4 + 10;
    let mut value = string("");
    for _ in 0..2 {
        value = (BINXML, [&HEADER[..], &instance(definition, &[value])].concat());
    }
    let answer = {
        chunk.record(1, 1, &body, &[value.clone()]);
        // and as many records of this kind as fit: every one costs, all together are limited
        for id in 2..500 {
            chunk.record(id, 1, &body, &[value.clone()]);
        }
        bounded(chunk.finish(), PATIENCE)
    };
    assert!(answer.records.is_empty() && answer.codes().iter().all(|&c| c == 4), "{:?}", answer.codes());
    // 14 records of 7 MB, each within the limit of a record: the chunk gives 16 MB and no more
    let mut chunk = Chunk::new(1);
    let body = [Node::Element(places(0, 700))];
    for id in 1..=14 {
        chunk.record(id, 1, &body, &[string(&"&".repeat(2_000))]);
    }
    let answer = bounded(chunk.finish(), PATIENCE);
    assert_eq!((answer.ids(), answer.codes()), (vec![1, 2], vec![4; 12]));
}

#[test]
fn names_that_grow_when_they_are_only_named() {
    // a name of 20,000 letters, named by 4 bytes in 2,000 start tags and end tags; and again by other templates that lie inside the first
    let long: String = "Ж".repeat(20_000);
    let mut chunk = Chunk::new(1);
    let body = [Node::Element((0..1_500).fold(element("A"), |e, _| e.child(element(&long))))];
    chunk.record(1, 1, &body, &[]);
    let answer = bounded(chunk.finish(), PATIENCE);
    assert_eq!(answer.codes(), [4]);
    // 250 different attributes with names of 12,000 letters in one element: names may lie over each other
    let mut chunk = Chunk::new(1);
    chunk.record_with(1, |c| {
        c.put(&HEADER);
        let names = c.at() as u32 + 200;
        c.put(&[0x41, 0, 0, 0, 0]);
        let at = c.at() as u32 + 4;
        c.put(&at.to_le_bytes());
        c.put(&[0, 0, 0, 0, 0, 0, 1, 0, b'A', 0, 0, 0]);
        c.put(&[0; 4]);
        for n in 0..250u32 {
            c.put(&[0x46]);
            c.put(&(names + 3_000 + 2 * n).to_le_bytes());
            c.put(&[5, 1, 0, 0]);
        }
        c.put(&[3]);
        // every place can be the start of a name: length and letters are all 0x3131, "ㄱ" … 12,593 letters
        while c.at() < 60_000 {
            c.put(&[0x31, 0x31]);
        }
    });
    let answer = bounded(chunk.finish(), PATIENCE);
    assert_eq!(answer.records.len(), 0, "{:?}", answer.problems);
}

#[test]
fn a_free_space_pointer_that_lies() {
    let good = simple(1, 5);
    let free = u32::from_le_bytes(good[48..52].try_into().unwrap());
    let answer = read_chunk(&good);
    let offsets: Vec<u32> = answer.records.iter().map(|r| r.offset).collect();
    for pointer in [0, 1, 100, 511, 513, 539, offsets[1] - 1, offsets[1], offsets[1] + 1, offsets[2] + 27, free - 1, free, free + 1, free + 100, 65_535, 65_536, 65_537, 0x8000_0000, u32::MAX] {
        let mut chunk = good.clone();
        chunk[48..52].copy_from_slice(&pointer.to_le_bytes());
        seal(&mut chunk);
        let answer = read_chunk(&chunk);
        let whole = offsets.iter().skip(1).chain([&free]).filter(|&&end| (513..=65_536).contains(&pointer) && end <= pointer).count();
        assert_eq!(answer.ids(), (1..=whole as u64).collect::<Vec<_>>(), "pointer {pointer}");
        assert_eq!(answer.codes().is_empty(), pointer == free || offsets[1..].contains(&pointer), "pointer {pointer}: {:?}", answer.problems);
    }
    // 512: there are no records
    let mut chunk = good;
    chunk[48..52].copy_from_slice(&512u32.to_le_bytes());
    seal(&mut chunk);
    assert_eq!(read_chunk(&chunk).end, Some([0; 5]));
}

#[test]
fn text_that_is_no_text() {
    let units: Vec<u16> = (0..0x100).chain([0xD7FF, 0xD800, 0x41, 0xDC00, 0xDBFF, 0xDBFF, 0xDFFF, 0xE000, 0xFFFD, 0xFFFE, 0xFFFF, 0xD800]).collect();
    // without the NUL, that ends a text
    let bytes: Vec<u8> = units[1..].iter().flat_map(|u| u.to_le_bytes()).collect();
    let counted = [&[(bytes.len() / 2) as u8, (bytes.len() / 512) as u8], bytes.as_slice()].concat();
    let raw = |before: &[u8]| Node::Raw([before, &counted].concat());
    // `data_xml` checks the text as an XML reader would
    let xml = data_xml(vec![Node::Element(element("D").attribute_of("a", vec![Node::Value(DATA, STRING), raw(&[0x45, 1])]).value(DATA, STRING).with(raw(&[5, 1])).with(raw(&[7])))], &[(STRING, bytes.clone())]).unwrap();
    assert_eq!(xml.matches("\u{D7FF}_A_").count(), 5);
    assert!(xml.contains("________\t\n__\r__"));
    let xml = data_xml(vec![Node::Element(element("D").value(DATA, ANSI))], &[(ANSI, (1..=255).collect())]).unwrap();
    assert!(xml.ends_with("\u{FE}\u{FF}</D>"));
    for unit in units {
        let nodes = |name: String| vec![Node::Element(element(&name)), Node::Element(element("B").attribute(&name, text("x")))];
        let single = String::from_utf16_lossy(&[unit]);
        let result = data_xml(nodes(format!("a{single}b")), &[]);
        assert!(result.is_ok() || result.unwrap_err().code == 3, "{unit:#x}");
        // a character by its number
        let result = data_xml(vec![Node::Element(element("D").attribute("a", Node::Character(unit)).with(Node::Character(unit)))], &[]);
        assert!(result.is_ok(), "{unit:#x}: {result:?}");
    }
}

#[test]
fn names_that_would_break_out_of_the_markup() {
    for name in ["", "a b", "a>", "a/", "a='1'", "a><b/", "<b", "a&b", "a:b:c", "1a", "a\u{0}", "a\u{2028}b", "😀"] {
        let nodes = [element(name), element("D").attribute(name, text("x")), element("D").attribute("a", text("x")).attribute(name, text("x")), element("D").with(Node::Instruction(name.into(), "x".into()))];
        for node in nodes {
            let problem = data_xml(vec![Node::Element(node.clone())], &[]).expect_err("a problem");
            assert_eq!(problem.code, 3, "{node:?}");
        }
    }
    // the same attribute twice is no XML either
    assert_eq!(data_xml(vec![Node::Element(element("D").attribute("a", text("1")).attribute("a", text("2")))], &[]).unwrap_err().code, 3);
}

/// A log that is not the same at every look.
struct Unsteady<F: Fn(u64, usize) -> io::Result<usize> + Sync> {
    file: Vec<u8>,
    reads: AtomicU64,
    /// How much of a read succeeds, by its number.
    get: F,
}

impl<F: Fn(u64, usize) -> io::Result<usize> + Sync> Source for Unsteady<F> {
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
        let got = (self.get)(self.reads.fetch_add(1, Ordering::Relaxed), buf.len())?;
        let got = got.min(buf.len());
        Source::read_at(&self.file, &mut buf[..got], offset)
    }
}

fn unsteady(file: &[u8], get: impl Fn(u64, usize) -> io::Result<usize> + Sync) -> Result<Answer, Failure> {
    let source = Unsteady { file: file.to_vec(), reads: AtomicU64::new(0), get };
    let mut stream = Vec::new();
    engine::run(&source, file.len() as u64, &mut stream, 3).map(|_| read_stream(&stream))
}

#[test]
fn a_file_that_shrinks_changes_or_cannot_be_read_while_it_is_read() {
    let file = log::log(&(0..10).map(|i| simple(1 + 3 * i, 3)).collect::<Vec<_>>());
    // little by little, as a slow network share gives it
    assert_eq!(unsteady(&file, |n, asked| Ok(if n % 3 == 0 { 1 } else { asked / 2 + 1 })).unwrap(), read(&file));
    // from some read on the file is empty: the start of the log is lost, or some chunks are
    for from in [0, 1, 2, 5, 8] {
        match unsteady(&file, |n, asked| Ok(if n < from { asked } else { 0 })) {
            Err(Failure::NotALog(_)) => assert_eq!(from, 0),
            Ok(answer) => assert!(answer.codes().iter().all(|&c| c == 5) && answer.records.len() + 3 * answer.problems.len() == 30, "{answer:?}"),
            Err(other) => panic!("{other:?}"),
        }
    }
    // some reads fail, or are interrupted
    let answer = unsteady(&file, |n, asked| if n % 5 == 4 { Err(io::ErrorKind::PermissionDenied.into()) } else { Ok(asked) }).unwrap();
    assert!(!answer.codes().is_empty() && answer.codes().iter().all(|&c| c == 1));
    assert_eq!(unsteady(&file, |n, asked| if n % 2 == 1 { Err(io::ErrorKind::Interrupted.into()) } else { Ok(asked) }).unwrap(), read(&file));
    assert!(matches!(unsteady(&file, |_, _| Err(io::ErrorKind::PermissionDenied.into())), Err(Failure::Input)));
    // the file grew: only what was there at the start is read
    let mut grown = file.clone();
    grown.extend(simple(31, 3));
    let mut stream = Vec::new();
    engine::run(&grown, file.len() as u64, &mut stream, 3).unwrap();
    assert_eq!(read_stream(&stream).ids(), (1..=30).collect::<Vec<_>>());
}

/// 4 GiB and 20 chunks: zeros, then chunks with records.
struct Large {
    header: Vec<u8>,
    chunks: Vec<Vec<u8>>,
    from: u64,
}

impl Source for Large {
    fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
        if offset < 4096 {
            return Source::read_at(&self.header, buf, offset);
        }
        let (index, at) = ((offset - 4096) / CHUNK_SIZE as u64, (offset - 4096) % CHUNK_SIZE as u64);
        match index.checked_sub(self.from).and_then(|i| self.chunks.get(i as usize)) {
            Some(chunk) => Source::read_at(chunk, buf, at),
            None => {
                buf.fill(0);
                Ok(buf.len())
            }
        }
    }
}

#[test]
fn a_log_of_more_than_four_gib() {
    let from = (4u64 << 30) / CHUNK_SIZE as u64 + 10;
    let source = Large { header: file_header(0), chunks: vec![simple(4, 3), simple(7, 3), simple(1, 3)], from };
    let length = 4096 + (from + 3) * CHUNK_SIZE as u64;
    let mut stream = Vec::new();
    engine::run(&source, length, &mut stream, 4).unwrap();
    let answer = read_stream(&stream);
    assert_eq!((answer.ids(), answer.end.unwrap()), ((1..=9).collect(), [3, 0, 9, 0, length]));
    assert_eq!(answer.records.iter().map(|r| r.chunk as u64 - from).collect::<Vec<_>>(), [2, 2, 2, 0, 0, 0, 1, 1, 1]);
}

/// Takes some bytes, then fails.
struct Closes(usize);

impl Write for Closes {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        let n = bytes.len().min(self.0);
        self.0 -= n;
        if n == 0 { Err(io::ErrorKind::BrokenPipe.into()) } else { Ok(n) }
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

#[test]
fn a_reader_that_goes_away() {
    // chunks with much output, so that some of it is handed over in parts
    let long = string(&"&".repeat(1_000));
    let chunks: Vec<_> = (0..20u64)
        .map(|i| {
            let mut chunk = Chunk::new(1 + 50 * i);
            for id in 1 + 50 * i..=50 + 50 * i {
                chunk.record(id, 1, &[Node::Element((0..20).fold(element("A"), |e, _| e.value(0, STRING)))], &[if id % 50 == 1 { long.clone() } else { string("x") }]);
            }
            chunk.finish()
        })
        .collect();
    let file = log::log(&chunks);
    let mut stream = Vec::new();
    engine::run(&file, file.len() as u64, &mut stream, 4).unwrap();
    for keep in [0, 1, 7, 8, 9, 1000, stream.len() / 2, stream.len() - 1] {
        assert!(matches!(engine::run(&file, file.len() as u64, &mut Closes(keep), 4), Err(Failure::Output)), "{keep} bytes");
    }
    assert!(engine::run(&file, file.len() as u64, &mut Closes(stream.len()), 4).is_ok());
}

#[test]
fn a_reader_that_stands_still_makes_the_engine_wait() {
    struct Gate(Arc<(Mutex<bool>, Condvar)>);
    impl Write for Gate {
        fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
            if bytes != b"LAMOTOR1" {
                let _open = self.0.1.wait_while(self.0.0.lock().unwrap(), |open| !*open).unwrap();
            }
            Ok(bytes.len())
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }
    struct Counts(Vec<u8>, AtomicUsize);
    impl Source for Counts {
        fn read_at(&self, buf: &mut [u8], offset: u64) -> io::Result<usize> {
            if buf.len() == CHUNK_SIZE {
                self.1.fetch_add(1, Ordering::SeqCst);
            }
            Source::read_at(&self.0, buf, offset)
        }
    }
    let source = Counts(log::log(&(0..60).map(|i| simple(1 + 3 * i, 3)).collect::<Vec<_>>()), AtomicUsize::new(0));
    let gate = Arc::new((Mutex::new(false), Condvar::new()));
    std::thread::scope(|scope| {
        let run = scope.spawn(|| engine::run(&source, source.0.len() as u64, &mut Gate(gate.clone()), 4));
        // the engine reads ahead a little, and then no further
        let mut before = usize::MAX;
        while before != source.1.load(Ordering::SeqCst) {
            before = source.1.load(Ordering::SeqCst);
            std::thread::sleep(Duration::from_millis(200));
        }
        assert!((1..=9).contains(&before), "{before} chunks read ahead");
        *gate.0.lock().unwrap() = true;
        gate.1.notify_all();
        assert_eq!(run.join().unwrap().unwrap().records, 180);
    });
}
