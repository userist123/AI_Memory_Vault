//! The engine of LogAnalyzer DFIR that reads Windows event logs (EVTX). README.md says what it does and how it is used.
//! A log is evidence from a station that may be compromised: every byte of it is hostile input. No unsafe code, no dependencies.
#![forbid(unsafe_code)]

pub mod binxml;
pub mod container;
pub mod crc32;
pub mod engine;
pub mod frames;
pub mod names;
pub mod text;
pub mod values;
