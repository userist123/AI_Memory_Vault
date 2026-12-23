//! Fast path in front of hook_enforce_route.py, which runs on every tool call.
//!
//!     gate <hook_enforce_route.py>      decide the call on standard input, or pass it to the hook
//!     gate --check <hook_enforce_route.py>   is this program built for that hook?
//!
//! It answers one question: is it certain that the hook would allow this call without a message and without
//! changing its state? Then it exits 0 with no output. Otherwise, and whenever it is not sure, it starts the hook
//! with the bytes it received and passes on its output and exit code. The rules live in the hook: `is_quiet` mirrors
//! its needs_no_decision(), and may only ever be stricter. No deny text, allowlist or route logic belongs here.
//!
//! Mirrors: 53a01b65b5d0964be58b21e3c43862b610e1b1ef7f5a0d0af5356099a59579b9
//! (sha256 of the mirrored Python source; test_cost_router_native_gate.py prints the new value once the rules change)

use std::borrow::Cow;
use std::collections::HashSet;
use std::env;
use std::ffi::OsStr;
use std::fs::File;
use std::io::{self, ErrorKind, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{exit, Command, Output, Stdio};
use std::thread;

/// The hook this program was built for. A program left over from another release, a project copy of the hook with
/// other rules or a damaged hook does not match, and then the hook itself decides.
const HOOK_SHA256: Option<&str> = option_env!("COST_ROUTER_HOOK_SHA256");
const GUARDED_ROLES: [&str; 3] = ["fable-executor", "dfir-analyst", "test-author"];
const WRITE_TOOLS: [&str; 3] = ["Edit", "Write", "NotebookEdit"]; // the first one carries the critical questions
const ASKED_ROLES: [&str; 2] = ["vault-worker", "workflow-step"]; // their definition holds them
const LONG_WAIT_MS: u32 = 120_000; // the hook has a note for a subagent whose command may take longer
const MAX_COMMAND: usize = 2000; // characters: the hook takes no longer command for a router call
const MAX_INPUT: usize = 16 << 20; // a larger call is passed on without being parsed
const MAX_FILE: u64 = 1 << 20; // state and marker files are far below 1 KiB, .seen (500 keys) about 25 KiB, the hook below 100 KiB
const MAX_DEPTH: usize = 64;
const MAX_NUMBER: usize = 300; // Python refuses integers of more than 4300 digits, or of fewer when told so

fn main() {
    std::panic::set_hook(Box::new(|_| {}));
    let mut args = env::args_os().skip(1);
    let first = args.next().unwrap_or_default();
    if first == "--check" {
        let ready = is_built_for(Path::new(&args.next().unwrap_or_default()));
        println!("{}", if ready { "ready" } else { "built for another hook" });
        exit(if ready { 0 } else { 1 });
    }
    if first.is_empty() {
        eprintln!("usage: gate <hook_enforce_route.py>");
        exit(2);
    }
    let hook = PathBuf::from(first);
    let mut input = Vec::new();
    let complete = io::stdin().lock().read_to_end(&mut input).is_ok() && input.len() <= MAX_INPUT;
    let quiet = || is_quiet(&input).is_some() && is_built_for(&hook);
    if complete && std::panic::catch_unwind(std::panic::AssertUnwindSafe(quiet)).unwrap_or(false) {
        return;
    }
    exit(hand_over(&hook, &input));
}

// ---- the question ---------------------------------------------------------------------------------------------------

/// Some(()) when the hook would certainly stay silent; None when it would not, or when that is not certain.
fn is_quiet(input: &[u8]) -> Option<()> {
    let Value::Object(call) = parse(input)? else { return None };
    let role = plain(text(&call, "agent_type")?)?.to_ascii_lowercase();
    if GUARDED_ROLES.iter().any(|name| role.contains(name)) {
        return None;
    }
    let off = plain_env("COST_ROUTER_OFF")?.to_ascii_lowercase();
    if ["1", "true", "yes", "on"].contains(&off.as_str()) {
        return Some(());
    }
    if plain_env("COST_ROUTER_ENFORCE")? == "0" {
        return Some(());
    }
    let changes = WRITE_TOOLS.contains(&text(&call, "tool_name")?) && !ASKED_ROLES.contains(&role.as_str());
    if !plain(text(&call, "agent_id")?)?.is_empty() || in_subagents_dir(text(&call, "transcript_path")?) {
        let agent = text(&call, "agent_id")?; // with its outer spaces, as the hook writes it
        return if changes {
            was_told(&call, "ask", agent)
        } else {
            ends_soon(&call).or_else(|| was_told(&call, "cache", agent))
        };
    }
    let session = plain(text(&call, "session_id")?)?;
    if !is_session_id(session) {
        return Some(());
    }

    let raw = match read_file(&session_file(session, ".json")?) {
        Err(error) if error.kind() == ErrorKind::NotFound => return Some(()),
        other => other.ok()?,
    };
    let Value::Object(state) = parse(&raw)? else { return None };
    match get(&state, "format") {
        None | Some(Value::Number("1")) => {}
        _ => return None,
    }
    if let Some(tool_input) = shell_input(&call)? {
        let command = text(tool_input, "command")?;
        if command.replace(['"', '\''], "").contains("route") && is_single(command) {
            return None;
        }
    }
    if changes {
        was_told(&call, "ask", text(&state, "prompt_hash")?)?;
    }
    if !is_true(get(&state, "subagent"))? || is_true(get(&state, "delegated"))? {
        return Some(());
    }
    let epoch = text(&state, "epoch")?;
    if epoch.is_empty() || !epoch.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-') {
        return None;
    }
    let marker = read_file(&session_file(session, ".delegated")?).ok()?;
    (marker.trim_ascii() == epoch.as_bytes()).then_some(())
}

/// The input of a shell call, Some(None) for the call of another tool.
fn shell_input<'a>(call: &'a Object<'a>) -> Option<Option<&'a Object<'a>>> {
    if !["Bash", "PowerShell"].contains(&text(call, "tool_name")?) {
        return Some(None);
    }
    let Some(Value::Object(tool_input)) = get(call, "tool_input") else { return None };
    Some(Some(tool_input))
}

/// Some(()) for a call that cannot hold a subagent for more than two minutes.
fn ends_soon(call: &Object) -> Option<()> {
    let Some(tool_input) = shell_input(call)? else { return Some(()) };
    let limit = match get(tool_input, "timeout") {
        None | Some(Value::Null) => 0,
        Some(Value::Number(limit)) => limit.parse::<u32>().ok()?,
        _ => return None,
    };
    let default = plain_env("BASH_DEFAULT_TIMEOUT_MS")?;
    (limit <= LONG_WAIT_MS && (limit > 0 || default.is_empty())).then_some(())
}

/// Some(()) when the hook has recorded that this agent, or the job of the owner, had this note.
fn was_told(call: &Object, note: &str, who: &str) -> Option<()> {
    let session = plain(text(call, "session_id")?)?;
    if who.is_empty() || !is_session_id(session) {
        return None;
    }
    let raw = read_file(&session_file(session, ".seen")?).ok()?;
    let Value::Object(seen) = parse(&raw)? else { return None };
    get(&seen, &format!("{note}:{who}")).map(|_| ())
}

/// Mirrors _tokens(): false for a chain, a pipe, a script or an unfinished quote. None of them can be a router call.
fn is_single(command: &str) -> bool {
    if command.chars().count() > MAX_COMMAND || command.contains(['\n', '\r', '\0', '`']) || command.contains("$(") {
        return false;
    }
    let (mut quote, mut in_word) = (None, false);
    for c in command.chars() {
        match (quote, c) {
            (Some(open), _) if c == open => quote = None,
            (Some(_), _) => {}
            (None, '"' | '\'') => (quote, in_word) = (Some(c), true),
            (None, ' ' | '\t') => in_word = false,
            (None, ';' | '&' | '|' | '<' | '>' | '(' | ')' | '{' | '}') => return false,
            (None, '#') if !in_word => return false,
            _ => in_word = true,
        }
    }
    quote.is_none()
}

/// A text field, empty when missing or null. Any other type is left to the hook, which turns it into text its own way.
fn text<'a>(object: &'a Object<'a>, key: &str) -> Option<&'a str> {
    match get(object, key) {
        None | Some(Value::Null) => Some(""),
        Some(Value::Text(value)) => Some(value),
        _ => None,
    }
}

/// The text without outer spaces, when it is printable ASCII: Python strips and lowers more characters than Rust.
fn plain(value: &str) -> Option<&str> {
    value.bytes().all(|c| (0x20..0x7f).contains(&c)).then(|| value.trim_matches(' '))
}

fn plain_env(name: &str) -> Option<String> {
    match env::var(name) {
        Ok(value) => plain(&value).map(str::to_owned),
        Err(env::VarError::NotPresent) => Some(String::new()),
        Err(_) => None,
    }
}

fn is_true(value: Option<&Value>) -> Option<bool> {
    match value {
        None | Some(Value::Null) => Some(false),
        Some(Value::Bool(value)) => Some(*value),
        Some(Value::Text(value)) => Some(!value.is_empty()),
        _ => None,
    }
}

fn in_subagents_dir(path: &str) -> bool {
    let mut parts = path.split(['/', '\\']);
    parts.next_back(); // the file itself
    parts.any(|part| part == "subagents")
}

fn is_session_id(id: &str) -> bool {
    (1..=128).contains(&id.len())
        && id.bytes().all(|c| c.is_ascii_alphanumeric() || b"_.-".contains(&c))
        && id != "."
        && id != ".."
}

/// What Python's expanduser("~") returns. Without the variable Python asks the system: left to the hook.
fn home() -> Option<PathBuf> {
    let dir = PathBuf::from(env::var_os(if cfg!(windows) { "USERPROFILE" } else { "HOME" })?);
    dir.is_absolute().then_some(dir)
}

fn session_file(session: &str, suffix: &str) -> Option<PathBuf> {
    Some(home()?.join(".claude").join("cache").join("cost-router").join(format!("route-{session}{suffix}")))
}

fn read_file(path: &Path) -> io::Result<Vec<u8>> {
    let mut data = Vec::new();
    File::open(path)?.take(MAX_FILE + 1).read_to_end(&mut data)?;
    if data.len() as u64 > MAX_FILE {
        return Err(ErrorKind::InvalidData.into());
    }
    Ok(data)
}

fn is_built_for(hook: &Path) -> bool {
    match (HOOK_SHA256, read_file(hook)) {
        (Some(expected), Ok(source)) => sha256_hex(&source) == expected,
        _ => false,
    }
}

// ---- handing the call over ------------------------------------------------------------------------------------------

/// Same search as the launcher in install.py, for what this program cannot start itself (a script named `python`).
const LAUNCHER: &str = r#"for py in python3 python; do if "$py" -c "import sys" >/dev/null 2>&1; then "$py" -I "$1"; exit $?; fi; done; exit 0"#;

fn hand_over(hook: &Path, input: &[u8]) -> i32 {
    for python in ["python3", "python"] {
        let Some(output) = run(python, &[OsStr::new("-I"), hook.as_os_str()], input) else { continue };
        // The launcher first asks whether this Python works. That costs a second start, so it is asked only when the
        // answer matters: a stub (Windows Store, a version manager without a version) fails too.
        if output.status.success() || works(python) {
            return pass_on(&output);
        }
    }
    let shell = if cfg!(windows) { "sh" } else { "/bin/sh" };
    match run(shell, &[OsStr::new("-c"), OsStr::new(LAUNCHER), OsStr::new("sh"), hook.as_os_str()], input) {
        Some(output) => pass_on(&output),
        None => 0, // no Python on this machine: the launcher allows the call
    }
}

fn run(program: &str, args: &[&OsStr], input: &[u8]) -> Option<Output> {
    let mut child = Command::new(program)
        .args(args)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .ok()?;
    let mut pipe = child.stdin.take()?;
    thread::scope(|scope| {
        scope.spawn(move || {
            let _ = pipe.write_all(input); // a program that does not read its input is no error
        });
        child.wait_with_output().ok()
    })
}

fn works(python: &str) -> bool {
    let mut probe = Command::new(python);
    probe.args(["-c", "import sys"]).stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null());
    probe.status().is_ok_and(|status| status.success())
}

fn pass_on(output: &Output) -> i32 {
    let written = io::stdout().write_all(&output.stdout).and_then(|()| io::stdout().flush());
    let _ = io::stderr().write_all(&output.stderr);
    if written.is_err() {
        return 2; // the answer may have been a denial and nobody received it: block
    }
    match exit_code(output) {
        1 | 126 | 127 => 3, // the launcher reads these as "the gate could not start"; to Claude Code 3 is the same as 1
        code => code,
    }
}

#[cfg(unix)]
fn exit_code(output: &Output) -> i32 {
    use std::os::unix::process::ExitStatusExt;
    output.status.code().unwrap_or_else(|| 128 + output.status.signal().unwrap_or(0))
}

#[cfg(not(unix))]
fn exit_code(output: &Output) -> i32 {
    output.status.code().unwrap_or(1)
}

// ---- JSON -----------------------------------------------------------------------------------------------------------

/// Accepts less than Python's json.loads and reads what it accepts identically. Not accepted, so left to the hook:
/// invalid UTF-8, a byte order mark, duplicate keys, lone surrogates, NaN and Infinity, deep nesting, long numbers.
enum Value<'a> {
    Null,
    Bool(bool),
    Number(&'a str),
    Text(Cow<'a, str>),
    Array,
    Object(Object<'a>),
}

type Object<'a> = Vec<(Cow<'a, str>, Value<'a>)>;

fn get<'a>(object: &'a Object<'a>, key: &str) -> Option<&'a Value<'a>> {
    object.iter().find(|(name, _)| name == key).map(|(_, value)| value)
}

fn parse(raw: &[u8]) -> Option<Value<'_>> {
    let mut parser = Parser { text: std::str::from_utf8(raw).ok()?, at: 0 };
    let value = parser.value(0)?;
    parser.space();
    (parser.at == parser.text.len()).then_some(value)
}

struct Parser<'a> {
    text: &'a str,
    at: usize,
}

impl<'a> Parser<'a> {
    fn peek(&self) -> Option<u8> {
        self.text.as_bytes().get(self.at).copied()
    }

    fn take(&mut self, wanted: u8) -> Option<()> {
        (self.peek()? == wanted).then(|| self.at += 1)
    }

    fn space(&mut self) {
        while matches!(self.peek(), Some(b' ' | b'\t' | b'\n' | b'\r')) {
            self.at += 1;
        }
    }

    fn word(&mut self, word: &str, value: Value<'a>) -> Option<Value<'a>> {
        self.text.as_bytes()[self.at..].starts_with(word.as_bytes()).then(|| {
            self.at += word.len();
            value
        })
    }

    fn value(&mut self, depth: usize) -> Option<Value<'a>> {
        if depth > MAX_DEPTH {
            return None;
        }
        self.space();
        match self.peek()? {
            b'{' => self.object(depth),
            b'[' => self.array(depth),
            b'"' => self.string().map(Value::Text),
            b't' => self.word("true", Value::Bool(true)),
            b'f' => self.word("false", Value::Bool(false)),
            b'n' => self.word("null", Value::Null),
            _ => self.number(),
        }
    }

    fn object(&mut self, depth: usize) -> Option<Value<'a>> {
        self.take(b'{')?;
        let mut items = Object::new();
        let mut seen = HashSet::new();
        self.space();
        if self.take(b'}').is_some() {
            return Some(Value::Object(items));
        }
        loop {
            self.space();
            let key = self.string()?;
            if !seen.insert(key.clone()) {
                return None;
            }
            self.space();
            self.take(b':')?;
            items.push((key, self.value(depth + 1)?));
            self.space();
            if self.take(b'}').is_some() {
                return Some(Value::Object(items));
            }
            self.take(b',')?;
        }
    }

    fn array(&mut self, depth: usize) -> Option<Value<'a>> {
        self.take(b'[')?;
        self.space();
        if self.take(b']').is_some() {
            return Some(Value::Array);
        }
        loop {
            self.value(depth + 1)?;
            self.space();
            if self.take(b']').is_some() {
                return Some(Value::Array);
            }
            self.take(b',')?;
        }
    }

    fn digits(&mut self) -> Option<()> {
        let start = self.at;
        while self.peek().is_some_and(|c| c.is_ascii_digit()) {
            self.at += 1;
        }
        (self.at > start).then_some(())
    }

    fn number(&mut self) -> Option<Value<'a>> {
        let start = self.at;
        let _ = self.take(b'-');
        if self.take(b'0').is_none() {
            self.digits()?;
        }
        if self.take(b'.').is_some() {
            self.digits()?;
        }
        if matches!(self.peek(), Some(b'e' | b'E')) {
            self.at += 1;
            if matches!(self.peek(), Some(b'+' | b'-')) {
                self.at += 1;
            }
            self.digits()?;
        }
        (self.at - start <= MAX_NUMBER).then(|| Value::Number(&self.text[start..self.at]))
    }

    fn string(&mut self) -> Option<Cow<'a, str>> {
        self.take(b'"')?;
        let mut out = Cow::Borrowed("");
        loop {
            let start = self.at;
            while !matches!(self.peek()?, b'"' | b'\\' | 0..=0x1f) {
                self.at += 1;
            }
            out += &self.text[start..self.at]; // borrows as long as there is no escape
            match self.peek()? {
                b'"' => {
                    self.at += 1;
                    return Some(out);
                }
                b'\\' => {
                    self.at += 1;
                    let c = self.escape()?;
                    out.to_mut().push(c);
                }
                _ => return None, // a control character
            }
        }
    }

    fn escape(&mut self) -> Option<char> {
        let c = self.peek()?;
        self.at += 1;
        Some(match c {
            b'"' | b'\\' | b'/' => c as char,
            b'b' => '\u{8}',
            b'f' => '\u{c}',
            b'n' => '\n',
            b'r' => '\r',
            b't' => '\t',
            b'u' => {
                let first = self.hex4()?;
                if !(0xd800..0xdc00).contains(&first) {
                    return char::from_u32(first); // None for a low surrogate on its own
                }
                self.take(b'\\')?;
                self.take(b'u')?;
                let second = self.hex4()?;
                if !(0xdc00..0xe000).contains(&second) {
                    return None;
                }
                return char::from_u32(0x10000 + ((first - 0xd800) << 10) + (second - 0xdc00));
            }
            _ => return None,
        })
    }

    fn hex4(&mut self) -> Option<u32> {
        let digits = self.text.as_bytes().get(self.at..self.at + 4)?;
        self.at += 4;
        digits.iter().try_fold(0, |sum, c| Some(sum * 16 + (*c as char).to_digit(16)?))
    }
}

// ---- SHA-256 (FIPS 180-4); the standard library has none ------------------------------------------------------------

const ROUND: [u32; 64] = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98,
    0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786,
    0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8,
    0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967, 0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13,
    0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819,
    0xd6990624, 0xf40e3585, 0x106aa070, 0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a,
    0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7,
    0xc67178f2,
];

fn sha256_hex(data: &[u8]) -> String {
    let mut hash: [u32; 8] =
        [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];
    let mut padded = data.to_vec();
    padded.push(0x80);
    padded.resize((data.len() + 9).div_ceil(64) * 64 - 8, 0);
    padded.extend((data.len() as u64 * 8).to_be_bytes());
    for block in padded.chunks_exact(64) {
        let mut w = [0u32; 64];
        for (word, bytes) in w.iter_mut().zip(block.chunks_exact(4)) {
            *word = u32::from_be_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
        }
        for i in 16..64 {
            let (x, y) = (w[i - 15], w[i - 2]);
            let s0 = x.rotate_right(7) ^ x.rotate_right(18) ^ (x >> 3);
            let s1 = y.rotate_right(17) ^ y.rotate_right(19) ^ (y >> 10);
            w[i] = w[i - 16].wrapping_add(s0).wrapping_add(w[i - 7]).wrapping_add(s1);
        }
        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = hash;
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let choice = (e & f) ^ (!e & g);
            let t1 = h.wrapping_add(s1).wrapping_add(choice).wrapping_add(ROUND[i]).wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let t2 = s0.wrapping_add((a & b) ^ (a & c) ^ (b & c));
            (h, g, f, e, d, c, b, a) = (g, f, e, d.wrapping_add(t1), c, b, a, t1.wrapping_add(t2));
        }
        for (sum, value) in hash.iter_mut().zip([a, b, c, d, e, f, g, h]) {
            *sum = sum.wrapping_add(value);
        }
    }
    hash.iter().map(|word| format!("{word:08x}")).collect()
}
