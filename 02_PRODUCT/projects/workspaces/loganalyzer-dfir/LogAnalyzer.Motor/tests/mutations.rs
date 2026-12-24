//! Changes bytes of valid chunks, with a fixed seed, and reads what comes out: no panic, no result that breaks the contract or the limits, no XML
//! that a reader could not parse, and an end every time.
mod log;

use log::*;
use loganalyzer_motor::binxml::MAX_CHUNK_XML;
use loganalyzer_motor::container::{CHUNK_SIZE, FILE_HEADER_SIZE};
use loganalyzer_motor::engine::{self, ChunkReader, Failure};
use std::time::{Duration, Instant};

const INPUTS: u64 = 240_000;
const THREADS: u64 = 4;

/// SplitMix64.
struct Random(u64);

impl Random {
    fn next(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }

    fn below(&mut self, n: usize) -> usize {
        (self.next() % n as u64) as usize
    }
}

/// Chunks that hold every kind of token and value.
fn chunks() -> Vec<Vec<u8>> {
    let fixed: Vec<Value> = vec![
        (INT8, vec![0xFF]),
        (UINT8, vec![1]),
        (INT16, vec![1, 2]),
        (UINT16, vec![1, 2]),
        (INT32, vec![1, 2, 3, 4]),
        (UINT32, vec![1, 2, 3, 4]),
        (INT64, vec![9; 8]),
        (UINT64, vec![9; 8]),
        (FLOAT, 0.1f32.to_le_bytes().to_vec()),
        (DOUBLE, 1e300f64.to_le_bytes().to_vec()),
        (BOOL, vec![1, 0, 0, 0]),
        (BINARY, vec![1, 2, 3]),
        (GUID, vec![7; 16]),
        (SIZE_T, vec![1; 8]),
        (FILETIME, TIME.to_le_bytes().to_vec()),
        (SYSTEMTIME, [2024u16, 2, 4, 29, 23, 59, 58, 7].iter().flat_map(|n| n.to_le_bytes()).collect()),
        (SID, sid(&[21, 1, 2, 3])),
        (HEX32, vec![1, 2, 3, 4]),
        (HEX64, vec![1; 8]),
        string("a<b&'\"ț😀"),
        (ANSI, b"caf\xE9".to_vec()),
    ];
    let one_each = |values: &[Value]| values.iter().enumerate().map(|(i, v)| data(&format!("v{i}"), DATA + i as u16, v.0 & !ARRAY)).collect::<Vec<_>>();
    let mut every_type = Chunk::new(1);
    every_type.event(1, 1, one_each(&fixed), &fixed);
    every_type.event(2, 1, one_each(&fixed), &vec![null(); fixed.len()]);

    let arrays: Vec<Value> = fixed.iter().filter(|v| !matches!(v.0, STRING | ANSI | BINARY | SIZE_T)).map(|(kind, bytes)| (kind | ARRAY, bytes.repeat(3))).chain([(STRING | ARRAY, units("a\0b\0\0c\0")), (ANSI | ARRAY, b"a\0b\0".to_vec())]).collect();
    let mut every_array = Chunk::new(1);
    every_array.event(1, 1, one_each(&arrays), &arrays);

    let user_data = event(vec![Node::Element(element("UserData").value(DATA, BINXML))]);
    let mut nested = Chunk::new(1);
    for id in 1..=2 {
        nested.record_nested(id, 1, &user_data, &system(id), |c| {
            c.put(&[0x0F, 1, 1, 0]);
            let inner = [Node::Element(element("Outer").attribute("xmlns", text("urn:x")).child(element("Inner").depends_on(1).value(0, STRING)))];
            c.instance(2, &inner, &[string("text"), (UINT8, vec![1])]);
            c.put(&[0]);
        });
    }
    nested.record_nested(3, 1, &user_data, &system(3), |c| {
        c.put(&[0x0F, 1, 1, 0]);
        c.element(&element("A").attribute("k", text("v")).text("t").child(element("B")), false);
        c.put(&[0]);
    });

    let mut tokens = Chunk::new(1);
    let all = element("D")
        .attribute_of("a", vec![Node::Entity("apos".into()), Node::Character(65), text("x"), Node::Value(DATA, STRING)])
        .attribute("b", Node::Optional(DATA, STRING))
        .with(Node::Entity("amp".into()))
        .with(Node::Section("x<&]]>".into()))
        .with(Node::Instruction("target".into(), "a < b".into()))
        .with(Node::Character(0x219))
        .text("text")
        .child(element("E").value(DATA + 1, UINT16));
    tokens.event(1, 1, vec![Node::Element(all.clone())], &[string("value"), (UINT16 | ARRAY, vec![1, 0, 2, 0])]);
    tokens.record_with(2, |c| {
        c.put(&[0x0F, 1, 1, 0]);
        c.element(&element("Event").child(element("System").child(element("EventRecordID").text("5"))).child(element("Data").text("a").with(Node::Character(66))), false);
    });

    vec![every_type.finish(), every_array.finish(), nested.finish(), tokens.finish(), simple(1, 4)]
}

/// One to four changes between the start of the chunk and a little behind its records.
fn change(chunk: &mut [u8], used: usize, random: &mut Random) {
    const TOKENS: [u8; 24] = [0, 1, 0x41, 2, 3, 4, 5, 0x45, 6, 0x46, 7, 0x47, 8, 0x48, 9, 0x49, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x21, 0x81];
    const NUMBERS: [u32; 12] = [0, 1, 0x7F, 0xFF, 511, 512, 0x7FFF, 0xFFFF, 0x1_0000, 0x7FFF_FFFF, 0x8000_0000, u32::MAX];
    for _ in 0..=random.below(4) {
        // the header of the chunk seldom, the records mostly
        let at = if random.below(8) == 0 { random.below(512) } else { 512 + random.below((used + 16).min(CHUNK_SIZE) - 512) };
        let number = if random.below(3) == 0 { random.below(CHUNK_SIZE) as u32 } else { NUMBERS[random.below(NUMBERS.len())] };
        match random.below(8) {
            0 => chunk[at] = random.next() as u8,
            1 => chunk[at] ^= 1 << random.below(8),
            2 => chunk[at] = TOKENS[random.below(TOKENS.len())],
            3 => chunk[at] = chunk[at].wrapping_add(if random.below(2) == 0 { 1 } else { 0xFF }),
            4 if at + 2 <= CHUNK_SIZE => chunk[at..at + 2].copy_from_slice(&(number as u16).to_le_bytes()),
            5 if at + 4 <= CHUNK_SIZE => chunk[at..at + 4].copy_from_slice(&number.to_le_bytes()),
            6 => {
                let length = 1 + random.below(40);
                let from = random.below(used - length);
                chunk.copy_within(from..from + length, at.min(CHUNK_SIZE - length));
            }
            // everything behind the place moves by some bytes
            _ => {
                let by = 1 + random.below(8);
                if at + by < used {
                    if random.below(2) == 0 { chunk.copy_within(at + by..used, at) } else { chunk.copy_within(at..used, (at + by).min(CHUNK_SIZE - (used - at))) }
                }
            }
        }
    }
}

#[test]
fn changed_chunks_never_break_the_contract() {
    let start = Instant::now();
    let originals = chunks();
    for chunk in &originals {
        let answer = read_chunk(chunk);
        assert!(answer.problems.is_empty(), "{:?}", answer.problems);
    }
    let counts: Vec<[u64; 7]> = std::thread::scope(|scope| {
        let work: Vec<_> = (0..THREADS).map(|t| scope.spawn({
            let originals = &originals;
            move || {
                let mut random = Random(0x4C41_4D4F_544F_5231 + t);
                // records that came through, then problems by their code
                let mut counts = [0; 7];
                let mut file = log::log(&originals[..1]);
                let mut out = Vec::new();
                for n in 0..INPUTS / THREADS {
                    let original = &originals[random.below(originals.len())];
                    let used = u32::from_le_bytes(original[48..52].try_into().unwrap()) as usize;
                    let chunk = &mut file[FILE_HEADER_SIZE..];
                    chunk.copy_from_slice(original);
                    change(chunk, used, &mut random);
                    match random.below(16) {
                        0 => {}
                        1 => seal_header(chunk),
                        _ => seal(chunk),
                    }
                    out.clear();
                    let totals = ChunkReader::new(&file, file.len() as u64).chunk(0, &mut out, &mut |_| true).unwrap();
                    assert!(out.len() <= MAX_CHUNK_XML + 1024 * 1024, "seed {t}, input {n}: {} bytes", out.len());
                    let answer = read_frames(&out);
                    assert_eq!((answer.records.len() as u64, answer.problems.len() as u64), (totals.records, totals.problems));
                    counts[0] += totals.records;
                    counts[6] += totals.records.min(1);
                    for problem in &answer.problems {
                        counts[problem.code as usize] += 1;
                    }
                    for record in &answer.records {
                        if let Err(why) = xml::check(&record.xml) {
                            panic!("seed {t}, input {n}: {why}: {}", record.xml);
                        }
                    }
                }
                counts
            }
        })).collect();
        work.into_iter().map(|w| w.join().unwrap()).collect()
    });
    let sum = |i: usize| counts.iter().map(|c| c[i]).sum::<u64>();
    println!("{INPUTS} inputs in {:?}: {} records, problems by code {:?}, {} inputs with records", start.elapsed(), sum(0), [sum(1), sum(2), sum(3), sum(4)], sum(6));
    // the changes reach every stage: some are harmless, some stop at the checksums, at a record, in the binary XML
    assert!(sum(6) > INPUTS / 4 && sum(1) > 1000 && sum(2) > 1000 && sum(3) > INPUTS / 8, "{counts:?}");
    assert!(start.elapsed() < Duration::from_secs(if cfg!(debug_assertions) { 600 } else { 60 }), "{:?}", start.elapsed());
}

#[test]
fn changed_files_never_break_the_contract() {
    let good = log::log(&[simple(10, 3), simple(13, 3), Chunk::new(1).finish(), simple(1, 3), simple(4, 3), simple(7, 3)]);
    let mut random = Random(7);
    let mut refused = 0;
    for n in 0..3_000 {
        let mut file = good.clone();
        for _ in 0..=random.below(3) {
            // headers of the file and of the chunks
            let at = match random.below(3) {
                0 => random.below(128),
                _ => FILE_HEADER_SIZE + random.below(6) * CHUNK_SIZE + random.below(600),
            };
            file[at] = random.next() as u8;
            if at >= FILE_HEADER_SIZE && random.below(3) != 0 {
                let chunk = (at - FILE_HEADER_SIZE) / CHUNK_SIZE;
                seal(&mut file[FILE_HEADER_SIZE + chunk * CHUNK_SIZE..][..CHUNK_SIZE]);
            }
        }
        if random.below(4) == 0 {
            file.truncate(random.below(file.len()));
        }
        let mut stream = Vec::new();
        match engine::run(&file, file.len() as u64, &mut stream, 1 + random.below(4)) {
            Ok(totals) => {
                let answer = read_stream(&stream);
                assert_eq!((answer.records.len() as u64, answer.problems.len() as u64), (totals.records, totals.problems), "input {n}");
                assert!(answer.records.iter().all(|r| xml::check(&r.xml).is_ok()), "input {n}");
            }
            Err(Failure::NotALog(_)) => {
                assert!(stream.is_empty());
                refused += 1;
            }
            Err(other) => panic!("input {n}: {other:?}"),
        }
    }
    assert!((50..2_000).contains(&refused), "{refused}");
}
