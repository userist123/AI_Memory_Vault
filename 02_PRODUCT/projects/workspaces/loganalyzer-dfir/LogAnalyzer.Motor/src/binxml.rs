//! Binary XML to the XML text Windows gives for the same record.
//!
//! A record is a fragment: as a rule one instance of a template, which is the XML of the event with numbered gaps, and the values for the
//! gaps. A value can hold a fragment again. A template is read once in a chunk and kept as a list of steps ([`Op`]): text that is already
//! escaped, and the places of the values. Rendering a record is walking that list.
//!
//! Every number in a record can lie. What keeps a hostile record harmless: offsets are only used through checked slices of the chunk; a
//! template cannot hold a template instance, and the fragment in a value lies inside its record, so nothing contains itself; nesting, output
//! and work are limited, for a record and for all records of a chunk (a value can be named by thousands of gaps, whose fragments name
//! values by thousands of gaps).

use crate::container::{CHUNK_HEADER_SIZE, CHUNK_SIZE, u16_at, u32_at};
use crate::frames::Code;
use crate::names::{self, Name};
use crate::text::{self, MAX_BYTES_PER_UNIT, Place};
use crate::values;
use std::ops::Range;

/// Elements inside elements.
pub const MAX_DEPTH: usize = 64;
/// XML of one record. The largest record (64 KiB) of ordinary structure gives a few hundred KiB.
pub const MAX_RECORD_XML: usize = 8 * 1024 * 1024;
/// XML of all records of a chunk. The records of an ordinary chunk give a few hundred KiB.
pub const MAX_CHUNK_XML: usize = 2 * MAX_RECORD_XML;
/// Tokens read, steps walked, values and items written. The largest ordinary record needs some ten thousand.
const MAX_RECORD_WORK: u32 = 1 << 19;
const MAX_CHUNK_WORK: u32 = 1 << 22;
/// Text of all templates of a chunk.
const MAX_LITERALS: usize = 2 * 1024 * 1024;
const MAX_OPS: usize = 1 << 17;
const MAX_ATTRIBUTES: usize = 256;

/// Why a record is not rendered. The texts are ASCII and go into the problem frame.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Stop {
    /// The binary XML breaks its own rules, or holds something whose text on Windows is not known.
    Bad(&'static str),
    Limit(&'static str),
}

impl Stop {
    pub fn describe(self) -> (Code, &'static str) {
        match self {
            Stop::Bad(text) => (Code::BinXmlBad, text),
            Stop::Limit(text) => (Code::Limit, text),
        }
    }
}

const ENDS_EARLY: Stop = Stop::Bad("the binary XML ends early");
const TOO_MUCH_WORK: Stop = Stop::Limit("the record asks for too much work");
const TOO_MUCH_TEXT: Stop = Stop::Limit("the text of the record is too long");
const TOO_DEEP: Stop = Stop::Limit("elements are nested too deep");
const FORBIDDEN_NAME: Stop = Stop::Bad("a name that XML does not allow");

// Tokens. The bit 0x40 says that more of the same follows; where something follows can be seen from the next token.
const END: u8 = 0x00;
const ELEMENT: u8 = 0x01;
const ELEMENT_WITH_ATTRIBUTES: u8 = 0x41;
const START_TAG_ENDS: u8 = 0x02;
const EMPTY_ELEMENT_ENDS: u8 = 0x03;
const ELEMENT_ENDS: u8 = 0x04;
const TEXT: u8 = 0x05;
const ATTRIBUTE: u8 = 0x06;
const CDATA: u8 = 0x07;
const CHARACTER: u8 = 0x08;
const ENTITY: u8 = 0x09;
const PI_TARGET: u8 = 0x0A;
const PI_DATA: u8 = 0x0B;
const TEMPLATE_INSTANCE: u8 = 0x0C;
const SUBSTITUTION: u8 = 0x0D;
const OPTIONAL_SUBSTITUTION: u8 = 0x0E;
const FRAGMENT_HEADER: u8 = 0x0F;
const MORE: u8 = 0x40;

const ENTITIES: [(&str, char); 5] = [("amp", '&'), ("lt", '<'), ("gt", '>'), ("quot", '"'), ("apos", '\'')];

/// "No value": an element that does not depend on one.
const NO_SLOT: u16 = 0xFFFF;

#[derive(Debug, Clone, Copy)]
enum Op {
    /// `literals[start..end]`
    Text { start: u32, end: u32 },
    /// Go on at `to` when the value is null.
    Skip { slot: u16, to: u32 },
    /// The value inside an attribute.
    Attribute { slot: u16 },
    /// The value as content of an element, `depth` elements deep. When it is all the element holds, an array repeats the element: its
    /// start tag is written by the steps from `first` (text from `open`), its end tag is `literals[middle..close]`; otherwise `close` is 0.
    Content { slot: u16, depth: u8, first: u32, open: u32, middle: u32, close: u32 },
}

/// A template, or elements written into a fragment without one.
#[derive(Debug, Clone, Copy)]
struct Program {
    first: u32,
    last: u32,
    /// Where in the chunk it ends (its end token, or the token it does not know).
    end: u32,
    depth: u8,
    roots: u32,
    /// The value the (only) root element depends on.
    root_slot: u16,
    record_id: RecordId,
}

/// What `Event/System/EventRecordID` holds.
#[derive(Debug, Clone, Copy)]
enum RecordId {
    /// There is no such element, or something else in it.
    None,
    Slot(u16),
    /// A forwarded event states its number as text.
    Number(u64),
}

struct Known {
    at: u32,
    limit: u32,
    in_template: bool,
    program: Result<Program, Stop>,
}

#[derive(Debug, Clone, Copy)]
struct Value {
    at: u32,
    size: u16,
    kind: u8,
}

impl Value {
    fn bytes<'c>(&self, chunk: &'c [u8]) -> &'c [u8] {
        chunk.get(self.at as usize..self.at as usize + self.size as usize).unwrap_or(&[])
    }

    fn is_null(&self) -> bool {
        self.kind == values::NULL || self.size == 0 && values::fixed_size(self.kind).is_some()
    }
}

/// An element whose end was not read yet.
struct Open {
    name: Range<usize>,
    /// The step that leaves the element out, if it depends on a value.
    skip: Option<usize>,
    /// As in [`Op::Content`].
    first: usize,
    open: usize,
    /// The step of its value, while the element holds nothing else.
    value: Option<usize>,
    other: bool,
}

/// Renders the records of one chunk after the other; everything it allocates is used again.
pub struct Renderer {
    ops: Vec<Op>,
    literals: Vec<u8>,
    /// Text after this place of `literals` has no step yet.
    pending: usize,
    known: Vec<Known>,
    /// By place in the chunk: the chunk count (upper half) and the number in `known` (lower half).
    index: Vec<u32>,
    chunk_count: u16,
    /// Values of the instances that are being rendered, the innermost last.
    values: Vec<Value>,
    open: Vec<Open>,
    attributes: Vec<Range<usize>>,
    record_work: u32,
    chunk_work: u32,
    chunk_xml: usize,
    /// Longest `out` this record may lead to.
    limit: usize,
    /// Of the program that is being read.
    record_id_place: RecordId,
    /// Of the record that is being rendered.
    record_id: Option<u64>,
}

impl Default for Renderer {
    fn default() -> Self {
        Self::new()
    }
}

impl Renderer {
    pub fn new() -> Self {
        Renderer {
            ops: Vec::new(),
            literals: Vec::new(),
            pending: 0,
            known: Vec::new(),
            index: vec![0; CHUNK_SIZE],
            chunk_count: 0,
            values: Vec::new(),
            open: Vec::new(),
            attributes: Vec::new(),
            record_work: 0,
            chunk_work: MAX_CHUNK_WORK,
            chunk_xml: MAX_CHUNK_XML,
            limit: 0,
            record_id_place: RecordId::None,
            record_id: None,
        }
    }

    /// Forgets what belongs to the chunk before.
    pub fn start_chunk(&mut self) {
        self.ops.clear();
        self.literals.clear();
        self.pending = 0;
        self.known.clear();
        self.chunk_count = self.chunk_count.wrapping_add(1);
        if self.chunk_count == 0 {
            self.index.fill(0);
            self.chunk_count = 1;
        }
        self.chunk_work = MAX_CHUNK_WORK;
        self.chunk_xml = MAX_CHUNK_XML;
    }

    /// Appends the XML of the record whose binary XML is `chunk[region]`. On an error `out` holds a part of it, for the caller to remove.
    /// `chunk` is the whole chunk (offsets count from its start) and stays the same from one [`Self::start_chunk`] to the next.
    /// Returns the number in `Event/System/EventRecordID`, if the event states one.
    pub fn record(&mut self, chunk: &[u8], region: Range<usize>, out: &mut Vec<u8>) -> Result<Option<u64>, Stop> {
        let start = out.len();
        let work = MAX_RECORD_WORK.min(self.chunk_work);
        self.values.clear();
        self.record_work = work;
        self.record_id = None;
        self.limit = start + MAX_RECORD_XML.min(self.chunk_xml);
        let result = self.fragment(chunk, region, 0, true, out);
        self.chunk_work -= work - self.record_work;
        self.chunk_xml = self.chunk_xml.saturating_sub(out.len() - start);
        result.map(|()| self.record_id)
    }

    #[inline]
    fn work(&mut self, amount: u32) -> Result<(), Stop> {
        self.record_work = self.record_work.checked_sub(amount).ok_or_else(|| {
            self.record_work = 0;
            TOO_MUCH_WORK
        })?;
        Ok(())
    }

    /// `top` = the fragment is the record itself, which must be one element.
    fn fragment(&mut self, chunk: &[u8], region: Range<usize>, depth: usize, top: bool, out: &mut Vec<u8>) -> Result<(), Stop> {
        let end = region.end.min(chunk.len());
        let mut at = region.start;
        let mut roots = 0;
        while at < end {
            self.work(1)?;
            match chunk[at] {
                END => break,
                FRAGMENT_HEADER => at = header(chunk, at)?,
                TEMPLATE_INSTANCE => {
                    let written;
                    (at, written) = self.instance(chunk, at, end, depth, out)?;
                    roots += written;
                }
                _ => {
                    let program = self.program(chunk, at, end, false)?;
                    if program.end as usize == at {
                        return Err(Stop::Bad("an unknown token in the binary XML"));
                    }
                    self.run(chunk, program, self.values.len(), depth, out)?;
                    at = program.end as usize;
                    roots += program.roots;
                }
            }
        }
        if at > end {
            return Err(ENDS_EARLY);
        }
        if top && roots != 1 {
            return Err(Stop::Bad(if roots == 0 { "the event has no root element" } else { "the event has more than one root element" }));
        }
        Ok(())
    }

    /// The template instance at `at`: where it ends, and how many elements it wrote.
    fn instance(&mut self, chunk: &[u8], at: usize, end: usize, depth: usize, out: &mut Vec<u8>) -> Result<(usize, u32), Stop> {
        // token (1), 1 byte, id of the template (4), where its definition is (4), [the definition], number of values (4),
        // for each value: size (2), type (1), 1 byte; then the values
        let definition = u32_at(chunk, at + 6).ok_or(ENDS_EARLY)? as usize;
        let mut at = at + 10;
        if definition == at {
            at = template(chunk, definition)?.end;
        }
        let count = u32_at(chunk, at).ok_or(ENDS_EARLY)? as usize;
        at += 4;
        if at > end || count > (end - at) / 4 {
            return Err(ENDS_EARLY);
        }
        self.work(count as u32)?;
        let base = self.values.len();
        let mut value_at = at + count * 4;
        for spec in chunk[at..value_at].as_chunks::<4>().0 {
            let size = u16::from_le_bytes([spec[0], spec[1]]);
            self.values.push(Value { at: value_at as u32, size, kind: spec[2] });
            value_at += size as usize;
        }
        if value_at > end {
            return Err(ENDS_EARLY);
        }
        let body = template(chunk, definition)?;
        let program = self.program(chunk, body.start, body.end, true)?;
        self.run(chunk, program, base, depth, out)?;
        let left_out = program.root_slot != NO_SLOT && self.value(base, program.root_slot)?.is_null();
        self.values.truncate(base);
        Ok((value_at, if left_out { 0 } else { program.roots }))
    }

    /// The program for the binary XML at `at`, read once in a chunk.
    fn program(&mut self, chunk: &[u8], at: usize, limit: usize, in_template: bool) -> Result<Program, Stop> {
        let entry = self.index[at];
        if (entry >> 16) as u16 == self.chunk_count {
            let known = &self.known[(entry & 0xFFFF) as usize];
            if known.at as usize == at && known.limit as usize == limit && known.in_template == in_template {
                return known.program;
            }
        }
        if self.known.len() > 0xFFFF {
            return Err(TOO_MUCH_WORK);
        }
        let (ops, literals) = (self.ops.len(), self.literals.len());
        self.pending = literals;
        self.open.clear();
        self.record_id_place = RecordId::None;
        let program = self.compile(chunk, at, limit, in_template);
        if program.is_err() {
            self.ops.truncate(ops);
            self.literals.truncate(literals);
        }
        // Work that ran out says nothing about the template: the next record may have more of it.
        if program.is_ok() || program.is_err_and(|stop| stop != TOO_MUCH_WORK) {
            self.index[at] = (self.chunk_count as u32) << 16 | self.known.len() as u32;
            self.known.push(Known { at: at as u32, limit: limit as u32, in_template, program });
        }
        program
    }

    fn compile(&mut self, chunk: &[u8], start: usize, limit: usize, in_template: bool) -> Result<Program, Stop> {
        let first = self.ops.len() as u32;
        let mut at = start;
        let mut depth = 0;
        let mut roots = 0;
        let mut root_slot = NO_SLOT;
        while at < limit {
            self.work(1)?;
            let token = chunk[at];
            let text_before = self.literals.len();
            let outside = self.open.is_empty();
            match token {
                END => break,
                FRAGMENT_HEADER if outside && in_template => at = header(chunk, at)?,
                // In a fragment these are for the caller.
                FRAGMENT_HEADER | TEMPLATE_INSTANCE if outside && !in_template => break,
                ELEMENT | ELEMENT_WITH_ATTRIBUTES => {
                    // token (1), in a template: the value the element depends on (2), size (4), name, [size of the attributes (4)]
                    let mut slot = NO_SLOT;
                    at += 1;
                    if in_template {
                        slot = u16_at(chunk, at).ok_or(ENDS_EARLY)?;
                        at += 2;
                    }
                    if outside {
                        roots += 1;
                        root_slot = slot;
                    }
                    let name;
                    (name, at) = name_at(chunk, at + 4)?;
                    if token == ELEMENT_WITH_ATTRIBUTES {
                        at += 4;
                    }
                    at = self.start_tag(chunk, at, name, slot)?;
                    depth = depth.max(self.open.len());
                    if depth > MAX_DEPTH {
                        return Err(TOO_DEEP);
                    }
                }
                ELEMENT_ENDS if !outside => {
                    self.end_tag();
                    at += 1;
                }
                SUBSTITUTION | OPTIONAL_SUBSTITUTION if !outside && in_template => {
                    // token (1), value (2), type (1); the type that counts is the one stored with the value
                    let slot = u16_at(chunk, at + 1).ok_or(ENDS_EARLY)?;
                    at += 4;
                    self.step();
                    let middle = self.literals.len() as u32;
                    let depth = self.open.len() as u8;
                    let op = self.ops.len();
                    self.ops.push(Op::Content { slot, depth, first: 0, open: 0, middle, close: 0 });
                    if let Some(open) = self.open.last_mut() {
                        if open.value.is_some() {
                            open.other = true;
                        }
                        open.value = Some(op);
                    }
                }
                CDATA | 0x47 if !outside => {
                    let text;
                    (text, at) = counted_text(chunk, at + 1)?;
                    text::push_cdata(&mut self.literals, text);
                    // Windows writes a space after the section.
                    self.literals.push(b' ');
                    self.other_content();
                }
                PI_TARGET | 0x4A => {
                    let name;
                    (name, at) = name_at(chunk, at + 1)?;
                    if chunk.get(at) != Some(&PI_DATA) {
                        return Err(Stop::Bad("a processing instruction without data"));
                    }
                    let data;
                    (data, at) = counted_text(chunk, at + 1)?;
                    self.instruction(&name, data)?;
                    self.other_content();
                }
                _ if !outside => {
                    at = self.text_part(chunk, at, Place::Content)?.ok_or(Stop::Bad("an unknown token in the binary XML"))?;
                    self.other_content();
                }
                _ => return Err(Stop::Bad("an unknown token in the binary XML")),
            }
            self.added(text_before)?;
        }
        if at > limit || !self.open.is_empty() {
            return Err(ENDS_EARLY);
        }
        self.step();
        Ok(Program { first, last: self.ops.len() as u32, end: at as u32, depth: depth as u8, roots, root_slot, record_id: self.record_id_place })
    }

    /// Text that was added to the literals from `before` on: it must fit, and counts as work (a name of 60 KB is a reference of 4 bytes).
    fn added(&mut self, before: usize) -> Result<(), Stop> {
        if self.literals.len() > MAX_LITERALS || self.ops.len() > MAX_OPS {
            return Err(Stop::Limit("the templates of the chunk are too large"));
        }
        self.work((self.literals.len().saturating_sub(before) / 64) as u32)
    }

    /// Text, a character or an entity at `at`, appended to the literals; `None` for any other token.
    fn text_part(&mut self, chunk: &[u8], at: usize, place: Place) -> Result<Option<usize>, Stop> {
        Ok(Some(match chunk.get(at).ok_or(ENDS_EARLY)? & !MORE {
            TEXT => {
                if chunk.get(at + 1) != Some(&values::STRING) {
                    return Err(Stop::Bad("a text of an unknown type in the binary XML"));
                }
                let (text, next) = counted_text(chunk, at + 2)?;
                text::push_utf16(&mut self.literals, text, place);
                next
            }
            CHARACTER => {
                let unit = u16_at(chunk, at + 1).ok_or(ENDS_EARLY)? as u32;
                match char::from_u32(unit).filter(|&c| text::allowed(c)) {
                    Some(_) => {
                        self.literals.extend_from_slice(b"&#");
                        values::push_decimal(&mut self.literals, unit as u64);
                        self.literals.push(b';');
                    }
                    None => text::push_escaped(&mut self.literals, '\0', place),
                }
                at + 3
            }
            // Windows writes the character the entity stands for, escaped as in any text: `&quot;` comes out as `"`.
            ENTITY => {
                let (name, next) = name_at(chunk, at + 1)?;
                let character = ENTITIES.iter().find(|(entity, _)| name.is(entity)).ok_or(Stop::Bad("an entity that XML does not define"))?.1;
                text::push_escaped(&mut self.literals, character, place);
                next
            }
            _ => return Ok(None),
        }))
    }

    /// The attributes at `at` and the end of the start tag. Leaves the element open unless it ends there.
    fn start_tag(&mut self, chunk: &[u8], mut at: usize, name: Name, slot: u16) -> Result<usize, Stop> {
        self.other_content();
        let mut skip = None;
        if slot != NO_SLOT {
            skip = Some(self.skip_step(slot));
        }
        let (first, open) = (self.ops.len(), self.literals.len());
        self.literals.push(b'<');
        if !name.push(&mut self.literals) {
            return Err(FORBIDDEN_NAME);
        }
        let name = open + 1..self.literals.len();
        self.attributes.clear();
        loop {
            match chunk.get(at).ok_or(ENDS_EARLY)? & !MORE {
                START_TAG_ENDS => {
                    self.literals.push(b'>');
                    self.open.push(Open { name, skip, first, open, value: None, other: false });
                    break;
                }
                EMPTY_ELEMENT_ENDS => {
                    self.literals.extend_from_slice(b"/>");
                    self.end_skip(skip);
                    break;
                }
                ATTRIBUTE => at = self.attribute(chunk, at + 1)?,
                _ => return Err(Stop::Bad("an unknown token in a start tag")),
            }
        }
        Ok(at + 1)
    }

    fn attribute(&mut self, chunk: &[u8], at: usize) -> Result<usize, Stop> {
        let before = self.attributes.len();
        self.work(1 + before as u32 / 16)?;
        if before == MAX_ATTRIBUTES {
            return Err(Stop::Limit("an element has too many attributes"));
        }
        let (name, mut at) = name_at(chunk, at)?;
        // An attribute that is only an optional value is left out when the value is null.
        let mut skip = None;
        if chunk.get(at) == Some(&OPTIONAL_SUBSTITUTION) && !matches!(chunk.get(at + 4).map(|t| t & !MORE), Some(TEXT | CHARACTER | ENTITY | SUBSTITUTION | OPTIONAL_SUBSTITUTION)) {
            skip = Some(self.skip_step(u16_at(chunk, at + 1).ok_or(ENDS_EARLY)?));
        }
        self.literals.push(b' ');
        let start = self.literals.len();
        if !name.push(&mut self.literals) {
            return Err(FORBIDDEN_NAME);
        }
        let name = start..self.literals.len();
        if self.attributes.iter().any(|a| self.literals[a.clone()] == self.literals[name.clone()]) {
            return Err(Stop::Bad("an attribute appears twice in an element"));
        }
        self.attributes.push(name);
        self.literals.extend_from_slice(b"='");
        loop {
            match chunk.get(at) {
                Some(&(SUBSTITUTION | OPTIONAL_SUBSTITUTION)) => {
                    let slot = u16_at(chunk, at + 1).ok_or(ENDS_EARLY)?;
                    self.step();
                    self.ops.push(Op::Attribute { slot });
                    at += 4;
                }
                _ => match self.text_part(chunk, at, Place::Attribute)? {
                    Some(next) => at = next,
                    None => break,
                },
            }
            self.work(1)?;
        }
        self.literals.push(b'\'');
        self.end_skip(skip);
        self.added(start)?;
        Ok(at)
    }

    fn end_tag(&mut self) {
        let Some(open) = self.open.pop() else { return };
        let text_end = self.literals.len();
        let number_of_event = self.open.len() == 2 && self.literals[open.name.clone()] == *b"EventRecordID" && self.literals[self.open[1].name.clone()] == *b"System";
        self.literals.extend_from_slice(b"</");
        self.literals.extend_from_within(open.name.clone());
        self.literals.push(b'>');
        if let (Some(op), false) = (open.value, open.other) {
            if let Op::Content { slot, first, open: text, close, .. } = &mut self.ops[op] {
                (*first, *text, *close) = (open.first as u32, open.open as u32, self.literals.len() as u32);
                if number_of_event {
                    self.record_id_place = RecordId::Slot(*slot);
                }
            }
        } else if number_of_event && open.value.is_none() {
            let digits = &self.literals[open.name.end + 1..text_end];
            if let Some(number) = std::str::from_utf8(digits).ok().filter(|d| d.bytes().all(|b| b.is_ascii_digit())).and_then(|d| d.parse().ok()) {
                self.record_id_place = RecordId::Number(number);
            }
        }
        self.end_skip(open.skip);
    }

    /// `<?target data?>`; the data cannot be escaped, so data that would end the instruction is refused.
    fn instruction(&mut self, target: &Name, data: &[u8]) -> Result<(), Stop> {
        const BAD: Stop = Stop::Bad("a processing instruction that XML does not allow");
        self.literals.extend_from_slice(b"<?");
        let start = self.literals.len();
        if !target.push(&mut self.literals) || self.literals[start..].eq_ignore_ascii_case(b"xml") || self.literals[start..].contains(&b':') {
            return Err(BAD);
        }
        self.literals.push(b' ');
        for c in char::decode_utf16(data.as_chunks::<2>().0.iter().map(|u| u16::from_le_bytes(*u))) {
            match c {
                Ok('\0') => break,
                // Not escaped: `&` and `<` mean nothing here, and `>` only after `?`.
                Ok(c @ ('&' | '<' | '>')) => self.literals.push(c as u8),
                Ok(c) => text::push_escaped(&mut self.literals, c, Place::Content),
                Err(_) => self.literals.push(b'_'),
            }
        }
        if self.literals[start..].windows(2).any(|w| w == b"?>") {
            return Err(BAD);
        }
        self.literals.extend_from_slice(b"?>");
        Ok(())
    }

    /// The element that is open holds more than one value.
    fn other_content(&mut self) {
        if let Some(open) = self.open.last_mut() {
            open.other = true;
        }
    }

    /// Makes a step of the text that has none yet.
    fn step(&mut self) {
        if self.literals.len() > self.pending {
            self.ops.push(Op::Text { start: self.pending as u32, end: self.literals.len() as u32 });
            self.pending = self.literals.len();
        }
    }

    fn skip_step(&mut self, slot: u16) -> usize {
        self.step();
        self.ops.push(Op::Skip { slot, to: 0 });
        self.ops.len() - 1
    }

    fn end_skip(&mut self, skip: Option<usize>) {
        if let Some(op) = skip {
            self.step();
            let after = self.ops.len() as u32;
            if let Op::Skip { to, .. } = &mut self.ops[op] {
                *to = after;
            }
        }
    }

    /// `base` = where the values of the instance start in `values`.
    fn run(&mut self, chunk: &[u8], program: Program, base: usize, depth: usize, out: &mut Vec<u8>) -> Result<(), Stop> {
        if depth + program.depth as usize > MAX_DEPTH {
            return Err(TOO_DEEP);
        }
        if depth == 0 {
            match program.record_id {
                RecordId::None => {}
                RecordId::Number(number) => self.record_id = Some(number),
                RecordId::Slot(slot) => {
                    let value = self.value(base, slot)?;
                    self.record_id = value.bytes(chunk).try_into().ok().filter(|_| value.kind == values::UINT64).map(u64::from_le_bytes);
                }
            }
        }
        self.steps(chunk, program.first as usize..program.last as usize, 0, base, depth, out)
    }

    /// `from` = where the text of the first step starts, if later than the step says.
    fn steps(&mut self, chunk: &[u8], range: Range<usize>, from: usize, base: usize, depth: usize, out: &mut Vec<u8>) -> Result<(), Stop> {
        let mut at = range.start;
        while at < range.end {
            self.work(1)?;
            match self.ops[at] {
                Op::Text { start, end } => self.literal((start as usize).max(from)..end as usize, out)?,
                Op::Skip { slot, to } => {
                    if self.value(base, slot)?.is_null() {
                        at = to as usize;
                        continue;
                    }
                }
                Op::Attribute { slot } => {
                    let value = self.value(base, slot)?;
                    if !value.is_null() {
                        self.write_value(chunk, value, Place::Attribute, out)?;
                    }
                }
                Op::Content { slot, depth: inner, first, open, middle, close } => {
                    let value = self.value(base, slot)?;
                    if value.is_null() || value.size == 0 {
                        // nothing inside the element
                    } else if value.kind == values::BINXML {
                        let region = value.at as usize..value.at as usize + value.size as usize;
                        self.fragment(chunk, region, depth + inner as usize, false, out)?;
                    } else if value.kind & values::ARRAY == 0 {
                        self.write_value(chunk, value, Place::Content, out)?;
                    } else {
                        let start_tag = first as usize..at;
                        let end_tag = middle as usize..close as usize;
                        self.array(chunk, value, start_tag, open as usize, end_tag, base, depth, out)?;
                    }
                }
            }
            at += 1;
        }
        Ok(())
    }

    fn value(&self, base: usize, slot: u16) -> Result<Value, Stop> {
        self.values.get(base + slot as usize).copied().ok_or(Stop::Bad("the template names a value the record does not have"))
    }

    fn literal(&self, text: Range<usize>, out: &mut Vec<u8>) -> Result<(), Stop> {
        let text = &self.literals[text];
        if out.len() + text.len() > self.limit {
            return Err(TOO_MUCH_TEXT);
        }
        make_room(out, text.len(), self.limit);
        out.extend_from_slice(text);
        Ok(())
    }

    fn write_value(&self, chunk: &[u8], value: Value, place: Place, out: &mut Vec<u8>) -> Result<(), Stop> {
        make_room(out, value.size as usize * MAX_BYTES_PER_UNIT + 64, self.limit);
        values::push_value(out, value.kind, value.bytes(chunk), place)?;
        if out.len() > self.limit { Err(TOO_MUCH_TEXT) } else { Ok(()) }
    }

    /// `<Data>a</Data><Data>b</Data>`: the first item goes into the element that is open, every other one into an element of its own.
    #[allow(clippy::too_many_arguments)]
    fn array(&mut self, chunk: &[u8], array: Value, start_tag: Range<usize>, open: usize, end_tag: Range<usize>, base: usize, depth: usize, out: &mut Vec<u8>) -> Result<(), Stop> {
        if end_tag.end == 0 {
            return Err(Stop::Bad("an array beside other content of an element"));
        }
        let kind = array.kind & !values::ARRAY;
        let mut rest = array.bytes(chunk);
        let mut first = true;
        while !rest.is_empty() {
            self.work(1)?;
            let (item, after) = split_item(kind, rest)?;
            rest = after;
            if !first {
                self.literal(end_tag.clone(), out)?;
                self.steps(chunk, start_tag.clone(), open, base, depth, out)?;
            }
            first = false;
            make_room(out, item.len() * MAX_BYTES_PER_UNIT + 64, self.limit);
            values::push_item(out, kind, item, Place::Content)?;
            if out.len() > self.limit {
                return Err(TOO_MUCH_TEXT);
            }
        }
        Ok(())
    }
}

/// The first item of an array and what follows it.
fn split_item(kind: u8, array: &[u8]) -> Result<(&[u8], &[u8]), Stop> {
    const CUT: Stop = Stop::Bad("the size of an array does not fit its items");
    match kind {
        // Each text ends with a NUL; the last one may lack it.
        values::STRING => {
            let units = array.as_chunks::<2>().0;
            if units.len() * 2 != array.len() {
                return Err(CUT);
            }
            let length = units.iter().position(|u| *u == [0, 0]).unwrap_or(units.len());
            Ok((&array[..length * 2], &array[(length * 2 + 2).min(array.len())..]))
        }
        values::ANSI_STRING => {
            let length = array.iter().position(|b| *b == 0).unwrap_or(array.len());
            Ok((&array[..length], &array[(length + 1).min(array.len())..]))
        }
        values::SID => array.get(1).and_then(|&parts| array.split_at_checked(8 + 4 * parts as usize)).ok_or(CUT),
        _ => match values::fixed_size(kind) {
            Some(size) => array.split_at_checked(size).ok_or(CUT),
            None => Err(Stop::Bad("an array of a type whose items cannot be told apart")),
        },
    }
}

/// Room for `more` bytes without the usual doubling past the limit: many large results can wait to be written at the same time.
fn make_room(out: &mut Vec<u8>, more: usize, limit: usize) {
    let needed = out.len() + more;
    if needed > out.capacity() {
        let target = needed.max((out.capacity() * 2).max(256 * 1024).min(limit));
        out.reserve_exact(target - out.len());
    }
}

/// The fragment header at `at` (token, version 1.1, flags): where the next token is.
fn header(chunk: &[u8], at: usize) -> Result<usize, Stop> {
    match chunk.get(at + 1..at + 4) {
        Some([1, 1, _]) => Ok(at + 4),
        Some(_) => Err(Stop::Bad("an unknown version of binary XML")),
        None => Err(ENDS_EARLY),
    }
}

/// The binary XML of the template definition at `at`.
fn template(chunk: &[u8], at: usize) -> Result<Range<usize>, Stop> {
    // next template with the same hash (4), GUID (16), size (4)
    const OUTSIDE: Stop = Stop::Bad("a template lies outside the chunk");
    if at < CHUNK_HEADER_SIZE {
        return Err(OUTSIDE);
    }
    let size = u32_at(chunk, at + 20).ok_or(OUTSIDE)? as usize;
    let start = at + 24;
    let end = start.checked_add(size).filter(|&end| end <= chunk.len()).ok_or(OUTSIDE)?;
    Ok(start..end)
}

/// A name written as its place in the chunk (4 bytes), followed by the name itself the first time it is used; and what follows.
fn name_at(chunk: &[u8], at: usize) -> Result<(Name<'_>, usize), Stop> {
    let place = u32_at(chunk, at).ok_or(ENDS_EARLY)? as usize;
    let name = names::read(chunk, place).ok_or(Stop::Bad("a name lies outside the chunk"))?;
    let next = if place == at + 4 { name.end } else { at + 4 };
    Ok((name, next))
}

/// A number of UTF-16 units (2 bytes) and the units; and what follows.
fn counted_text(chunk: &[u8], at: usize) -> Result<(&[u8], usize), Stop> {
    let count = u16_at(chunk, at).ok_or(ENDS_EARLY)? as usize;
    let end = at + 2 + count * 2;
    Ok((chunk.get(at + 2..end).ok_or(ENDS_EARLY)?, end))
}
