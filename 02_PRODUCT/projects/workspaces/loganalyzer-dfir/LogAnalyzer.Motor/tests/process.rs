//! The program itself: its input, its output, its exit codes, its memory.
mod log;

use log::*;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::PathBuf;
use std::process::{Command, Output, Stdio};
use std::time::{Duration, Instant};

const EXE: &str = env!("CARGO_BIN_EXE_loganalyzer-motor");

/// A file that is deleted when the test ends.
struct Temporary(PathBuf);

impl Temporary {
    fn new(name: &str, content: &[u8]) -> Self {
        let path = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join(format!("{name}-{}.evtx", std::process::id()));
        std::fs::write(&path, content).unwrap();
        Temporary(path)
    }

    fn open(&self) -> File {
        File::open(&self.0).unwrap()
    }
}

impl Drop for Temporary {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

fn evtx(input: impl Into<Stdio>) -> Output {
    Command::new(EXE).arg("evtx").stdin(input).output().unwrap()
}

/// Exit code; nothing on the output; one short line of ASCII on the error output.
fn refused(output: &Output) -> i32 {
    assert!(output.stdout.is_empty());
    let line = std::str::from_utf8(&output.stderr).unwrap();
    assert!(line.starts_with("LogAnalyzer.Motor: ") && line.ends_with('\n') && line.lines().count() == 1 && line.len() < 200 && line.is_ascii(), "{line:?}");
    output.status.code().unwrap()
}

#[test]
fn a_log_on_standard_input() {
    let whole = log::log(&[simple(4, 3), simple(1, 3)]);
    let file = Temporary::new("good", &whole);
    // wherever the position of the open file is
    let mut open = file.open();
    open.seek(SeekFrom::End(0)).unwrap();
    let output = evtx(open);
    let answer = read_stream(&output.stdout);
    assert_eq!((output.status.code(), answer.ids(), answer.end), (Some(0), (1..=6).collect(), Some([2, 0, 6, 0, whole.len() as u64])));
    assert!(output.stderr.is_empty());
    // nothing of the environment is needed
    let output = Command::new(EXE).arg("evtx").env_clear().stdin(file.open()).output().unwrap();
    assert_eq!(read_stream(&output.stdout), answer);

    let mut damaged = whole;
    damaged[5000] ^= 1;
    let file = Temporary::new("damaged", &damaged);
    let output = evtx(file.open());
    let answer = read_stream(&output.stdout);
    assert_eq!((output.status.code(), answer.ids(), answer.codes()), (Some(2), vec![1, 2, 3], vec![1]));
}

#[test]
fn what_is_not_a_log() {
    for content in [b"".as_slice(), b"text", &[0; 100_000]] {
        let file = Temporary::new("other", content);
        assert_eq!(refused(&evtx(file.open())), 3);
    }
}

#[test]
fn a_pipe_is_refused_and_so_is_nothing() {
    let mut child = Command::new(EXE).arg("evtx").stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped()).spawn().unwrap();
    // it may be gone already
    let _ = child.stdin.take().unwrap().write_all(&log::log(&[simple(1, 3)]));
    assert_eq!(refused(&child.wait_with_output().unwrap()), 64);
    // a pipe that nobody writes to must not make it wait
    let child = Command::new(EXE).arg("evtx").stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped()).spawn().unwrap();
    assert_eq!(refused(&child.wait_with_output().unwrap()), 64);
    assert_eq!(refused(&evtx(Stdio::null())), 64);
}

#[test]
fn wrong_use() {
    let file = Temporary::new("arguments", &log::log(&[simple(1, 3)]));
    let path = file.0.to_str().unwrap();
    for arguments in [vec![], vec![path], vec!["evtx", path], vec!["EVTX"], vec!["--version", "x"], vec!["--help"], vec![""]] {
        let output = Command::new(EXE).args(&arguments).stdin(file.open()).output().unwrap();
        assert_eq!(refused(&output), 64, "{arguments:?}");
    }
}

#[test]
fn its_version() {
    let output = Command::new(EXE).arg("--version").output().unwrap();
    assert_eq!((output.status.code(), std::str::from_utf8(&output.stdout).unwrap().trim_end()), (Some(0), concat!("LogAnalyzer.Motor ", env!("CARGO_PKG_VERSION"), " flux 1")));
}

/// 40 chunks that each give as much output as the limits allow.
fn largest() -> Vec<u8> {
    let long = string(&"&".repeat(2_000));
    let body = [Node::Element((0..700).fold(element("A"), |e, _| e.value(0, STRING)))];
    let chunks: Vec<_> = (0..40)
        .map(|i| {
            let mut chunk = Chunk::new(1 + 3 * i);
            for id in 1 + 3 * i..=3 + 3 * i {
                chunk.record(id, 1, &body, &[long.clone()]);
            }
            chunk.finish()
        })
        .collect();
    log::log(&chunks)
}

#[test]
fn a_reader_that_goes_away_ends_it() {
    let file = Temporary::new("closed", &largest());
    let mut child = Command::new(EXE).arg("evtx").stdin(file.open()).stdout(Stdio::piped()).stderr(Stdio::piped()).spawn().unwrap();
    let mut some = [0; 1000];
    child.stdout.take().unwrap().read_exact(&mut some).unwrap();
    let start = Instant::now();
    let output = child.wait_with_output().unwrap();
    assert_eq!(output.status.code(), Some(70));
    assert!(start.elapsed() < Duration::from_secs(20));
}

/// The largest amount of memory the process ever held, in bytes.
#[cfg(target_os = "linux")]
fn peak(pid: u32) -> u64 {
    let status = std::fs::read_to_string(format!("/proc/{pid}/status")).unwrap();
    let line = status.lines().find(|l| l.starts_with("VmHWM:")).unwrap();
    line.split_whitespace().nth(1).unwrap().parse::<u64>().unwrap() * 1024
}

#[test]
#[cfg(target_os = "linux")]
fn its_memory_stays_bounded() {
    let file = Temporary::new("largest", &largest());
    let mut child = Command::new(EXE).arg("evtx").stdin(file.open()).stdout(Stdio::piped()).spawn().unwrap();
    let mut output = child.stdout.take().unwrap();
    // a reader that stands still for a while: everything that can wait in memory waits there
    std::thread::sleep(Duration::from_secs(2));
    let mut buffer = vec![0; 1024 * 1024];
    let (mut total, mut most) = (0, peak(child.id()));
    loop {
        let n = output.read(&mut buffer).unwrap();
        if n == 0 {
            break;
        }
        total += n as u64;
        if total % (64 * 1024 * 1024) < n as u64 {
            most = most.max(peak(child.id()));
        }
    }
    assert_eq!(child.wait().unwrap().code(), Some(2));
    println!("{} MB of output, at most {} MB of memory", total >> 20, most >> 20);
    assert!(total > 500 << 20 && most <= 256 << 20, "{total} bytes of output, {most} bytes of memory");
}
