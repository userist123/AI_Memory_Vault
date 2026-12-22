//! Binary XML to XML text.

use crate::frames::Code;
use std::ops::Range;

/// Why a record is not rendered.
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

#[derive(Default)]
pub struct Renderer {}

impl Renderer {
    pub fn new() -> Self {
        Self::default()
    }

    /// Forgets what belongs to the chunk before.
    pub fn start_chunk(&mut self) {}

    /// Appends the XML of the record whose binary XML is `chunk[region]`; on an error `out` holds a part of it.
    pub fn record(&mut self, _chunk: &[u8], _region: Range<usize>, _out: &mut Vec<u8>) -> Result<(), Stop> {
        Err(Stop::Bad("not written yet"))
    }
}
