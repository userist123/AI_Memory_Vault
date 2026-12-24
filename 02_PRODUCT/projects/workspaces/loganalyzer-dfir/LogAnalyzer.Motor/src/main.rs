//! `LogAnalyzer.Motor evtx`: the log is standard input, the stream of `frames.rs` is standard output. No file is opened by name, no
//! argument is a path, no environment variable is read, no network, no child process.
#![forbid(unsafe_code)]

use loganalyzer_motor::engine::{self, Failure};
use std::fs::File;
use std::io::{self, Write};
use std::process::ExitCode;

const DONE: u8 = 0;
const DONE_WITH_PROBLEMS: u8 = 2;
const NOT_A_LOG: u8 = 3;
const WRONG_USE: u8 = 64;
const INTERNAL_ERROR: u8 = 70;

fn main() -> ExitCode {
    // One short line without anything from the log, then the process aborts (`panic = "abort"`): the reader sees no end frame.
    std::panic::set_hook(Box::new(|info| {
        let at = info.location().map(|l| (l.file().rsplit(['/', '\\']).next().unwrap_or(""), l.line()));
        let (file, line) = at.unwrap_or(("?", 0));
        let _ = writeln!(io::stderr(), "LogAnalyzer.Motor: internal error at {file}:{line}");
    }));
    ExitCode::from(run())
}

fn run() -> u8 {
    let mut args = std::env::args_os().skip(1);
    match (args.next(), args.next()) {
        (Some(verb), None) if verb == "evtx" => evtx(),
        (Some(verb), None) if verb == "--version" => {
            let text = format!("LogAnalyzer.Motor {} flux {}\n", env!("CARGO_PKG_VERSION"), loganalyzer_motor::frames::STREAM_VERSION);
            match io::stdout().write_all(text.as_bytes()).and_then(|()| io::stdout().flush()) {
                Ok(()) => DONE,
                Err(_) => INTERNAL_ERROR,
            }
        }
        _ => fail(WRONG_USE, "use: LogAnalyzer.Motor evtx < log, or LogAnalyzer.Motor --version"),
    }
}

fn evtx() -> u8 {
    let Some((input, length)) = open_input() else {
        return fail(WRONG_USE, "standard input must be a log file, not a pipe or a terminal");
    };
    let Ok(mut output) = open_output() else {
        return fail(WRONG_USE, "there is no standard output");
    };
    match engine::run(&input, length, &mut output, engine::default_workers()) {
        Ok(totals) if totals.problems != 0 => DONE_WITH_PROBLEMS,
        Ok(_) => DONE,
        Err(Failure::NotALog(why)) => fail(NOT_A_LOG, why),
        Err(Failure::Input) => fail(INTERNAL_ERROR, "the log could not be read"),
        Err(Failure::Output) => fail(INTERNAL_ERROR, "the output could not be written"),
    }
}

fn fail(code: u8, line: &str) -> u8 {
    let _ = writeln!(io::stderr(), "LogAnalyzer.Motor: {line}");
    code
}

/// Standard input as a file that can be read at any offset, and its length; `None` for a pipe, a terminal or a device.
fn open_input() -> Option<(File, u64)> {
    if io::IsTerminal::is_terminal(&io::stdin()) {
        return None;
    }
    #[cfg(unix)]
    let input = File::from(std::os::fd::AsFd::as_fd(&io::stdin()).try_clone_to_owned().ok()?);
    #[cfg(windows)]
    let input = File::from(std::os::windows::io::AsHandle::as_handle(&io::stdin()).try_clone_to_owned().ok()?);
    let about = input.metadata().ok()?;
    if !about.is_file() {
        return None;
    }
    // Windows describes a pipe as a file without attributes and without times, if it describes it at all.
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        if about.creation_time() == 0 && about.last_write_time() == 0 {
            return None;
        }
    }
    let length = about.len();
    Some((input, length))
}

/// Standard output without the line buffer of `io::stdout()`.
fn open_output() -> io::Result<File> {
    #[cfg(unix)]
    return Ok(File::from(std::os::fd::AsFd::as_fd(&io::stdout()).try_clone_to_owned()?));
    #[cfg(windows)]
    return Ok(File::from(std::os::windows::io::AsHandle::as_handle(&io::stdout()).try_clone_to_owned()?));
}
