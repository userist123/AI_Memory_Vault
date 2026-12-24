//! The text of every value type, as `EvtRender` / `EventRecord.ToXml()` writes it on Windows Server 2025 (build 26100). README.md lists what
//! was compared with a real Windows and what could not be. A type or a size that is not known gives an error, never a guessed text.

use crate::binxml::Stop;
use crate::text::{Place, push_ansi, push_utf16};

pub const NULL: u8 = 0x00;
pub const STRING: u8 = 0x01;
pub const ANSI_STRING: u8 = 0x02;
pub const UINT64: u8 = 0x0A;
pub const BINARY: u8 = 0x0E;
pub const SID: u8 = 0x13;
pub const BINXML: u8 = 0x21;
pub const ARRAY: u8 = 0x80;

/// Size of a value of a type with a fixed one.
pub fn fixed_size(kind: u8) -> Option<usize> {
    Some(match kind {
        0x03 | 0x04 => 1,
        0x05 | 0x06 => 2,
        0x07 | 0x08 | 0x0B | 0x0D | 0x14 => 4,
        0x09 | 0x0A | 0x0C | 0x11 | 0x15 => 8,
        0x0F | 0x12 => 16,
        _ => return None,
    })
}

const WRONG_SIZE: Stop = Stop::Bad("the size of a value does not fit its type");

/// Appends the text of one value that is not an array, not null and not binary XML.
#[inline]
pub fn push_value(out: &mut Vec<u8>, kind: u8, value: &[u8], place: Place) -> Result<(), Stop> {
    match kind {
        STRING => {
            if value.len() % 2 != 0 {
                return Err(WRONG_SIZE);
            }
            push_utf16(out, value, place);
        }
        ANSI_STRING => push_ansi(out, value, place),
        0x03 => push_signed(out, i8::from_le_bytes(sized(value)?) as i64),
        0x04 => push_decimal(out, u8::from_le_bytes(sized(value)?) as u64),
        0x05 => push_signed(out, i16::from_le_bytes(sized(value)?) as i64),
        0x06 => push_decimal(out, u16::from_le_bytes(sized(value)?) as u64),
        0x07 => push_signed(out, i32::from_le_bytes(sized(value)?) as i64),
        0x08 => push_decimal(out, u32::from_le_bytes(sized(value)?) as u64),
        0x09 => push_signed(out, i64::from_le_bytes(sized(value)?)),
        0x0A => push_decimal(out, u64::from_le_bytes(sized(value)?)),
        0x0B => push_float(out, f32::from_le_bytes(sized(value)?) as f64, 7),
        0x0C => push_float(out, f64::from_le_bytes(sized(value)?), 15),
        // Any other number than 0 is true.
        0x0D => out.extend_from_slice(if u32::from_le_bytes(sized(value)?) != 0 { b"true" } else { b"false" }),
        BINARY => push_binary(out, value),
        0x0F => push_guid(out, &sized(value)?),
        // A pointer or size_t has the width of the station that wrote the log.
        0x10 if value.len() == 4 => push_hex(out, u32::from_le_bytes(sized(value)?) as u64),
        0x10 => push_hex(out, u64::from_le_bytes(sized(value)?)),
        0x11 => push_filetime(out, u64::from_le_bytes(sized(value)?)),
        0x12 => push_systemtime(out, &sized(value)?),
        SID => {
            if push_sid(out, value)? != value.len() {
                return Err(WRONG_SIZE);
            }
        }
        0x14 => push_hex(out, u32::from_le_bytes(sized(value)?) as u64),
        0x15 => push_hex(out, u64::from_le_bytes(sized(value)?)),
        _ => return Err(Stop::Bad("a value of an unknown type")),
    }
    Ok(())
}

/// Appends the text of one item of an array. Floating point numbers are the exception: Windows writes them longer there.
pub fn push_item(out: &mut Vec<u8>, kind: u8, value: &[u8], place: Place) -> Result<(), Stop> {
    match kind {
        0x0B => push_float(out, f32::from_le_bytes(sized(value)?) as f64, 32),
        0x0C => push_float(out, f64::from_le_bytes(sized(value)?), 32),
        _ => return push_value(out, kind, value, place),
    }
    Ok(())
}

fn sized<const N: usize>(value: &[u8]) -> Result<[u8; N], Stop> {
    value.try_into().map_err(|_| WRONG_SIZE)
}

static DIGIT_PAIRS: [[u8; 2]; 100] = {
    let mut t = [[0; 2]; 100];
    let mut i = 0;
    while i < 100 {
        t[i] = [b'0' + (i / 10) as u8, b'0' + (i % 10) as u8];
        i += 1;
    }
    t
};

const HEX: &[u8; 16] = b"0123456789abcdef";
const HEX_UPPER: &[u8; 16] = b"0123456789ABCDEF";

pub fn push_decimal(out: &mut Vec<u8>, mut n: u64) {
    let mut text = [0; 20];
    let mut at = text.len();
    while n >= 100 {
        at -= 2;
        text[at..at + 2].copy_from_slice(&DIGIT_PAIRS[(n % 100) as usize]);
        n /= 100;
    }
    if n >= 10 {
        at -= 2;
        text[at..at + 2].copy_from_slice(&DIGIT_PAIRS[n as usize]);
    } else {
        at -= 1;
        text[at] = b'0' + n as u8;
    }
    out.extend_from_slice(&text[at..]);
}

fn push_signed(out: &mut Vec<u8>, n: i64) {
    if n < 0 {
        out.push(b'-');
    }
    push_decimal(out, n.unsigned_abs());
}

/// `0x1f`: lower case, no leading zeros.
fn push_hex(out: &mut Vec<u8>, n: u64) {
    let digits = (u64::BITS - (n | 1).leading_zeros()).div_ceil(4);
    let mut text = *b"0x0000000000000000";
    for i in 0..digits {
        text[(1 + digits - i) as usize] = HEX[(n >> (4 * i) & 0xF) as usize];
    }
    out.extend_from_slice(&text[..2 + digits as usize]);
}

fn push_binary(out: &mut Vec<u8>, value: &[u8]) {
    out.reserve(value.len() * 2);
    out.extend(value.iter().flat_map(|b| [HEX_UPPER[(b >> 4) as usize], HEX_UPPER[(b & 0xF) as usize]]));
}

/// `{54849625-5478-4994-a5ba-3e3b0328c30d}`.
fn push_guid(out: &mut Vec<u8>, g: &[u8; 16]) {
    const ORDER: [usize; 16] = [3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15];
    const PLACE: [usize; 16] = [1, 3, 5, 7, 10, 12, 15, 17, 20, 22, 25, 27, 29, 31, 33, 35];
    let mut text = *b"{--------+----+----+----+------------}";
    for i in 0..16 {
        let b = g[ORDER[i]];
        text[PLACE[i]] = HEX[(b >> 4) as usize];
        text[PLACE[i] + 1] = HEX[(b & 0xF) as usize];
    }
    for i in [9, 14, 19, 24] {
        text[i] = b'-';
    }
    out.extend_from_slice(&text);
}

/// `S-1-5-18`; returns the bytes it takes.
pub fn push_sid(out: &mut Vec<u8>, sid: &[u8]) -> Result<usize, Stop> {
    const BAD: Stop = Stop::Bad("a security identifier is not valid");
    let Some((&[revision, count, a0, a1, a2, a3, a4, a5], rest)) = sid.split_first_chunk::<8>() else {
        return Err(BAD);
    };
    // The limits of Windows itself: SID_REVISION and SID_MAX_SUB_AUTHORITIES.
    let subs = rest.get(..count as usize * 4).filter(|_| revision == 1 && count <= 15).ok_or(BAD)?;
    out.extend_from_slice(b"S-1-");
    if a0 | a1 != 0 {
        out.extend_from_slice(b"0x");
        for b in [a0, a1, a2, a3, a4, a5] {
            out.extend_from_slice(&[HEX[(b >> 4) as usize], HEX[(b & 0xF) as usize]]);
        }
    } else {
        push_decimal(out, u32::from_be_bytes([a2, a3, a4, a5]) as u64);
    }
    for sub in subs.as_chunks::<4>().0 {
        out.push(b'-');
        push_decimal(out, u32::from_le_bytes(*sub) as u64);
    }
    Ok(8 + subs.len())
}

/// `2016-07-08T18:12:51.6816408Z`; `ticks` = 100 ns within the second.
fn push_time(out: &mut Vec<u8>, date: (u32, u32, u32), time: (u32, u32, u32), ticks: u32) {
    let pair = |n: u32| DIGIT_PAIRS[(n % 100) as usize];
    let mut text = *b"0000-00-00T00:00:00.0000000Z";
    // Windows writes the last four digits of the year.
    for (at, n) in [(0, date.0 / 100), (2, date.0), (5, date.1), (8, date.2), (11, time.0), (14, time.1), (17, time.2)] {
        text[at..at + 2].copy_from_slice(&pair(n));
    }
    for (at, n) in [(20, ticks / 100_000), (22, ticks / 1000), (24, ticks / 10)] {
        text[at..at + 2].copy_from_slice(&pair(n));
    }
    text[26] = b'0' + (ticks % 10) as u8;
    out.extend_from_slice(&text);
}

/// 100 ns since 1601. A value past 2^63 - 1 is no time for Windows: it writes zeros.
pub fn push_filetime(out: &mut Vec<u8>, filetime: u64) {
    if filetime > i64::MAX as u64 {
        return push_time(out, (0, 0, 0), (0, 0, 0), 0);
    }
    let seconds = filetime / 10_000_000;
    let day_second = (seconds % 86400) as u32;
    push_time(
        out,
        civil((seconds / 86400) as u32),
        (day_second / 3600, day_second / 60 % 60, day_second % 60),
        (filetime % 10_000_000) as u32,
    );
}

/// Year, month and day of a number of days since 1601-01-01 (Gregorian; Howard Hinnant's `civil_from_days`).
fn civil(days: u32) -> (u32, u32, u32) {
    // days from 0000-03-01 to 1601-01-01
    let z = days + 584_694;
    let era = z / 146_097;
    let doe = z % 146_097;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    (yoe + era * 400 + (month <= 2) as u32, month, day)
}

/// A date that does not exist gives 1601-01-01, as on Windows; the day of the week is not looked at.
fn push_systemtime(out: &mut Vec<u8>, value: &[u8; 16]) {
    let field = |i: usize| u16::from_le_bytes([value[2 * i], value[2 * i + 1]]) as u32;
    let (year, month, day) = (field(0), field(1), field(3));
    let (hour, minute, second, ms) = (field(4), field(5), field(6), field(7));
    let leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    let days = match month {
        2 => 28 + leap as u32,
        4 | 6 | 9 | 11 => 30,
        1..=12 => 31,
        _ => 0,
    };
    let exists = (1601..=30827).contains(&year) && (1..=days).contains(&day) && hour < 24 && minute < 60 && second < 60 && ms < 1000;
    if exists {
        push_time(out, (year, month, day), (hour, minute, second), ms * 10_000);
    } else {
        push_filetime(out, 0);
    }
}

/// `%.<precision>g` of the C library that Windows uses here (msvcrt): at least three digits in the exponent, `1.#INF` for infinity.
fn push_float(out: &mut Vec<u8>, x: f64, precision: usize) {
    if x.is_sign_negative() {
        out.push(b'-');
    }
    if x.is_infinite() {
        return out.extend_from_slice(b"1.#INF");
    }
    if x.is_nan() {
        const QUIET: u64 = 1 << 51;
        const INDEFINITE: u64 = 0xFFF8_0000_0000_0000;
        return out.extend_from_slice(match x.to_bits() {
            INDEFINITE => b"1.#IND",
            bits if bits & QUIET != 0 => b"1.#QNAN",
            _ => b"1.#SNAN",
        });
    }
    if x == 0.0 {
        return out.push(b'0');
    }
    // The formatter decides on the whole decimal value (a binary fraction always has one), never on a part of it, and takes one half to the
    // even digit: so does Windows Server 2025. The tests hold it to an exact calculation of their own.
    let rounded = format!("{:.*e}", precision - 1, x.abs());
    let (mantissa, exponent) = rounded.split_once('e').unwrap_or((&rounded, "0"));
    let exponent: i32 = exponent.parse().unwrap_or(0);
    let mut digits: Vec<u8> = mantissa.bytes().filter(u8::is_ascii_digit).collect();
    while digits.len() > 1 && digits.last() == Some(&b'0') {
        digits.pop();
    }
    if (-4..precision as i32).contains(&exponent) {
        if exponent < 0 {
            out.extend_from_slice(b"0.");
            out.extend(std::iter::repeat_n(b'0', (-1 - exponent) as usize));
            out.extend_from_slice(&digits);
        } else {
            let whole = exponent as usize + 1;
            for i in 0..whole {
                out.push(digits.get(i).copied().unwrap_or(b'0'));
            }
            if digits.len() > whole {
                out.push(b'.');
                out.extend_from_slice(&digits[whole..]);
            }
        }
    } else {
        out.push(digits[0]);
        if digits.len() > 1 {
            out.push(b'.');
            out.extend_from_slice(&digits[1..]);
        }
        out.extend_from_slice(if exponent < 0 { b"e-" } else { b"e+" });
        let n = exponent.unsigned_abs();
        if n < 100 {
            out.push(b'0');
        }
        if n < 10 {
            out.push(b'0');
        }
        push_decimal(out, n as u64);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn text(kind: u8, value: &[u8]) -> String {
        let mut out = Vec::new();
        push_value(&mut out, kind, value, Place::Content).unwrap();
        String::from_utf8(out).unwrap()
    }

    fn item(kind: u8, value: &[u8]) -> String {
        let mut out = Vec::new();
        push_item(&mut out, kind, value, Place::Content).unwrap();
        String::from_utf8(out).unwrap()
    }

    fn time(filetime: u64) -> String {
        text(0x11, &filetime.to_le_bytes())
    }

    #[test]
    fn integers() {
        assert_eq!(text(0x03, &[0x80]), "-128");
        assert_eq!(text(0x03, &[0x7F]), "127");
        assert_eq!(text(0x04, &[0xFF]), "255");
        assert_eq!(text(0x05, &i16::MIN.to_le_bytes()), "-32768");
        assert_eq!(text(0x06, &u16::MAX.to_le_bytes()), "65535");
        assert_eq!(text(0x07, &i32::MIN.to_le_bytes()), "-2147483648");
        assert_eq!(text(0x08, &u32::MAX.to_le_bytes()), "4294967295");
        assert_eq!(text(0x09, &i64::MIN.to_le_bytes()), "-9223372036854775808");
        assert_eq!(text(0x0A, &u64::MAX.to_le_bytes()), "18446744073709551615");
        for n in [0u64, 9, 10, 99, 100, 101, 999, 1000, 12_345, 1_000_000, 10_000_000_000_000_000_000] {
            assert_eq!(text(0x0A, &n.to_le_bytes()), n.to_string());
            assert_eq!(text(0x15, &n.to_le_bytes()), format!("{n:#x}"));
        }
        assert_eq!(text(0x14, &0u32.to_le_bytes()), "0x0");
        assert_eq!(text(0x14, &0xC000_006Du32.to_le_bytes()), "0xc000006d");
        assert_eq!(text(0x15, &u64::MAX.to_le_bytes()), "0xffffffffffffffff");
        assert_eq!(text(0x10, &0xABCu32.to_le_bytes()), "0xabc");
        assert_eq!(text(0x10, &0x7FF6_0000_0000u64.to_le_bytes()), "0x7ff600000000");
    }

    #[test]
    fn a_boolean_is_true_for_every_number_but_zero() {
        assert_eq!(text(0x0D, &0u32.to_le_bytes()), "false");
        for n in [1u32, 2, u32::MAX, 0x10000] {
            assert_eq!(text(0x0D, &n.to_le_bytes()), "true");
        }
    }

    #[test]
    fn binary_guid_and_strings() {
        assert_eq!(text(0x0E, &[0, 0xAB, 0x0F, 0xFF]), "00AB0FFF");
        assert_eq!(text(0x0E, &[]), "");
        assert_eq!(text(0x0F, &[1, 2, 3, 4, 5, 6, 7, 8, 9, 0xA, 0xB, 0xC, 0xD, 0xE, 0xF, 0xFA]), "{04030201-0605-0807-090a-0b0c0d0e0ffa}");
        assert_eq!(text(STRING, b"a\0<\0\0\0b\0"), "a&lt;");
        assert_eq!(text(STRING, &[]), "");
        assert_eq!(text(ANSI_STRING, b"a\xE9\0b"), "a\u{E9}");
    }

    #[test]
    fn security_identifiers() {
        let sid = |authority: [u8; 6], subs: &[u32]| {
            let mut b = vec![1, subs.len() as u8];
            b.extend(authority);
            b.extend(subs.iter().flat_map(|s| s.to_le_bytes()));
            b
        };
        assert_eq!(text(SID, &sid([0, 0, 0, 0, 0, 5], &[18])), "S-1-5-18");
        assert_eq!(text(SID, &sid([0, 0, 0, 0, 0, 0], &[0])), "S-1-0-0");
        assert_eq!(text(SID, &sid([0, 0, 0xFF, 0xFF, 0xFF, 0xFF], &[u32::MAX, 0])), "S-1-4294967295-4294967295-0");
        assert_eq!(text(SID, &sid([0, 1, 2, 3, 4, 0xAB], &[1])), "S-1-0x0001020304ab-1");
        assert_eq!(text(SID, &sid([0, 0, 0, 0, 0, 5], &[])), "S-1-5");
        assert_eq!(text(SID, &sid([0, 0, 0, 0, 0, 5], &[7; 15])), format!("S-1-5{}", "-7".repeat(15)));
        let mut out = Vec::new();
        for bad in [vec![], vec![1; 7], sid([0; 6], &[1])[..11].to_vec(), sid([0; 6], &[7; 16]), [sid([0; 6], &[1]), vec![0]].concat(), {
            let mut s = sid([0; 6], &[1]);
            s[0] = 2;
            s
        }] {
            assert!(push_value(&mut out, SID, &bad, Place::Content).is_err(), "{bad:?}");
        }
    }

    #[test]
    fn file_times() {
        assert_eq!(time(0), "1601-01-01T00:00:00.0000000Z");
        assert_eq!(time(1), "1601-01-01T00:00:00.0000001Z");
        assert_eq!(time(116_444_736_000_000_000), "1970-01-01T00:00:00.0000000Z");
        assert_eq!(time(133_170_048_001_234_567), "2023-01-01T00:00:00.1234567Z");
        // the last four digits of the year; the largest time; not a time
        assert_eq!(time(2_650_467_743_999_999_999), "9999-12-31T23:59:59.9999999Z");
        assert_eq!(time(2_650_467_744_000_000_000), "0000-01-01T00:00:00.0000000Z");
        assert_eq!(time(i64::MAX as u64), "0828-09-14T02:48:05.4775807Z");
        assert_eq!(time(i64::MAX as u64 + 1), "0000-00-00T00:00:00.0000000Z");
        assert_eq!(time(u64::MAX), "0000-00-00T00:00:00.0000000Z");
    }

    #[test]
    fn every_day_of_eight_centuries_follows_the_day_before() {
        let (mut y, mut m, mut d) = (1601, 1, 1);
        for day in 0..292_200 {
            assert_eq!(civil(day), (y, m, d));
            let leap = y % 4 == 0 && (y % 100 != 0 || y % 400 == 0);
            let last = [31, 28 + leap as u32, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31][m as usize - 1];
            (y, m, d) = if d < last { (y, m, d + 1) } else if m < 12 { (y, m + 1, 1) } else { (y + 1, 1, 1) };
        }
    }

    #[test]
    fn system_times() {
        let st = |f: [u16; 8]| text(0x12, &f.iter().flat_map(|n| n.to_le_bytes()).collect::<Vec<u8>>());
        assert_eq!(st([2024, 2, 0, 29, 1, 2, 3, 45]), "2024-02-29T01:02:03.0450000Z");
        assert_eq!(st([30827, 12, 9, 31, 23, 59, 59, 999]), "0827-12-31T23:59:59.9990000Z");
        for wrong in [[0; 8], [2023, 2, 0, 29, 0, 0, 0, 0], [2023, 13, 0, 1, 0, 0, 0, 0], [2023, 0, 0, 1, 0, 0, 0, 0], [2023, 4, 0, 31, 0, 0, 0, 0], [2023, 1, 0, 0, 0, 0, 0, 0], [2023, 1, 0, 1, 24, 0, 0, 0], [2023, 1, 0, 1, 0, 60, 0, 0], [2023, 1, 0, 1, 0, 0, 60, 0], [2023, 1, 0, 1, 0, 0, 0, 1000], [1600, 1, 0, 1, 0, 0, 0, 0], [30828, 1, 0, 1, 0, 0, 0, 0], [u16::MAX; 8]] {
            assert_eq!(st(wrong), "1601-01-01T00:00:00.0000000Z", "{wrong:?}");
        }
    }

    #[test]
    fn floating_point_numbers() {
        let f = |x: f32| text(0x0B, &x.to_le_bytes());
        let d = |x: f64| text(0x0C, &x.to_le_bytes());
        for (x, expected) in [(0.0, "0"), (-0.0, "-0"), (0.1, "0.1"), (2.0, "2"), (-1.5, "-1.5"), (1e-5, "1e-005"), (0.0001, "0.0001"), (1_000_000.0, "1000000"), (10_000_000.0, "1e+007"), (9_999_999.0, "9999999"), (16_777_216.0, "1.677722e+007"), (f32::MAX, "3.402823e+038"), (f32::MIN_POSITIVE, "1.175494e-038"), (f32::from_bits(1), "1.401298e-045"), (f32::INFINITY, "1.#INF"), (f32::NEG_INFINITY, "-1.#INF"), (f32::from_bits(0xFFC0_0000), "-1.#IND"), (f32::from_bits(0x7FC0_0000), "1.#QNAN")] {
            assert_eq!(f(x), expected, "{x:e}");
        }
        for (x, expected) in [(0.1, "0.1"), (1.0 / 3.0, "0.333333333333333"), (2.0 / 3.0, "0.666666666666667"), (123_456_789_012_345.0, "123456789012345"), (1e15, "1e+015"), (999_999_999_999_999.9, "1e+015"), (0.99999999999999999, "1"), (1e21, "1e+021"), (f64::MAX, "1.79769313486232e+308"), (f64::from_bits(1), "4.94065645841247e-324"), (f64::from_bits(0x7FF0_0000_0000_0001), "1.#SNAN"), (f64::from_bits(0xFFF8_0000_0000_0000), "-1.#IND"), (f64::from_bits(0xFFF8_0000_0000_0001), "-1.#QNAN"), (f64::INFINITY, "1.#INF"), (f64::NEG_INFINITY, "-1.#INF"), (f64::from_bits(0x7FF8_0000_0000_0000), "1.#QNAN")] {
            assert_eq!(d(x), expected, "{x:e}");
        }
        assert_eq!(item(0x0B, &1e10f32.to_le_bytes()), "10000000000");
        assert_eq!(item(0x0C, &0.1f64.to_le_bytes()), "0.10000000000000000555111512312578");
        assert_eq!(item(0x0C, &1e100f64.to_le_bytes()), "1.0000000000000000159028911097599e+100");
        assert_eq!(item(0x0C, &(-2.5f64).to_le_bytes()), "-2.5");
        assert_eq!(item(0x0B, &f32::NEG_INFINITY.to_le_bytes()), "-1.#INF");
        assert_eq!(item(0x0C, &f64::from_bits(0xFFF8_0000_0000_0000).to_le_bytes()), "-1.#IND");
    }

    #[test]
    fn one_half_goes_to_the_even_digit() {
        let f = |x: f32| text(0x0B, &x.to_le_bytes());
        let d = |x: f64| text(0x0C, &x.to_le_bytes());
        // The first two are what Windows Server 2025 wrote (channel Microsoft-WindowsAzure-Diagnostics/GuestAgent).
        for (x, expected) in [
            (4_335_642.5, "4335642"),
            (10_276_905.0, "1.02769e+007"),
            (4_335_643.5, "4335644"),
            (10_276_915.0, "1.027692e+007"),
            (1024.0625, "1024.062"),
            (1024.1875, "1024.188"),
            // through the nines
            (4_999_999.5, "5000000"),
            (10_999_995.0, "1.1e+007"),
            // a little more than one half, a little less
            (1024.0626, "1024.063"),
            (1024.0624, "1024.062"),
        ] {
            assert_eq!(f(x), expected, "{x:e}");
            assert_eq!(f(-x), format!("-{expected}"), "{x:e}");
        }
        for (x, expected) in [
            (562_949_953_421_312.5, "562949953421312"),
            (562_949_953_421_313.5, "562949953421314"),
            (562_949_953_421_312.6, "562949953421313"),
            (999_999_999_999_999.5, "1e+015"),
            (999_999_999_999_998.5, "999999999999998"),
            (1.000_000_000_000_005, "1.00000000000001"),
        ] {
            assert_eq!(d(x), expected, "{x:e}");
            assert_eq!(d(-x), format!("-{expected}"), "{x:e}");
        }
        // 33 digits, the last one 5: the item of an array keeps 32
        assert_eq!(item(0x0C, &(1.0 + 2f64.powi(-32)).to_le_bytes()), "1.0000000002328306436538696289062");
        assert_eq!(item(0x0C, &(1.0 + 3.0 * 2f64.powi(-32)).to_le_bytes()), "1.0000000006984919309616088867188");
    }

    #[test]
    fn where_the_form_with_an_exponent_begins() {
        let f = |x: f32| text(0x0B, &x.to_le_bytes());
        let d = |x: f64| text(0x0C, &x.to_le_bytes());
        // It is the exponent after the rounding that decides.
        for (x, expected) in [(0.0001, "0.0001"), (0.000_099_999_99, "9.999999e-005"), (0.000_099_999_996, "0.0001"), (9_999_999.0, "9999999"), (10_000_000.0, "1e+007"), (10_000_004.0, "1e+007"), (10_000_005.0, "1e+007"), (10_000_006.0, "1.000001e+007")] {
            assert_eq!(f(x), expected, "{x:e}");
        }
        for (x, expected) in [(0.0001, "0.0001"), (0.000_099_999_999_999_999_9, "9.99999999999999e-005"), (0.000_099_999_999_999_999_99, "0.0001"), (999_999_999_999_999.0, "999999999999999"), (999_999_999_999_999.4, "999999999999999"), (999_999_999_999_999.6, "1e+015")] {
            assert_eq!(d(x), expected, "{x:e}");
        }
        // the largest and the smallest numbers below the normal ones
        assert_eq!((f(f32::from_bits(0x007F_FFFF)), f(f32::from_bits(3))), ("1.175494e-038".into(), "4.203895e-045".into()));
        assert_eq!((d(f64::from_bits(0x000F_FFFF_FFFF_FFFF)), d(f64::from_bits(3))), ("2.2250738585072e-308".into(), "1.48219693752374e-323".into()));
    }

    /// `%.<precision>g` worked out with whole numbers only: every digit of the value (a binary fraction ends in decimal too), then one rounding.
    fn exact(x: f64, precision: usize) -> String {
        const LIMB: u64 = 1_000_000_000;
        let bits = x.to_bits();
        let (field, fraction) = ((bits >> 52 & 0x7FF) as i32, bits & ((1 << 52) - 1));
        let (mut whole, power) = if field == 0 { (fraction, -1074) } else { (fraction | 1 << 52, field - 1075) };
        // whole * 2^power = whole * 5^-power * 10^power for a negative power
        let mut limbs = Vec::new();
        while whole > 0 {
            limbs.push(whole % LIMB);
            whole /= LIMB;
        }
        for _ in 0..power.abs() {
            let mut carry = 0;
            for limb in &mut limbs {
                let n = *limb * if power < 0 { 5 } else { 2 } + carry;
                (*limb, carry) = (n % LIMB, n / LIMB);
            }
            if carry > 0 {
                limbs.push(carry);
            }
        }
        let all: String = limbs.iter().rev().map(|l| format!("{l:09}")).collect();
        let all = all.trim_start_matches('0').as_bytes();
        let mut exponent = all.len() as i32 - 1 + power.min(0);
        let mut digits = all[..precision.min(all.len())].to_vec();
        let rest = &all[digits.len()..];
        let half = rest.first().map(|&d| (d.cmp(&b'5')).then(if rest[1..].iter().any(|&d| d != b'0') { std::cmp::Ordering::Greater } else { std::cmp::Ordering::Equal }));
        let odd = digits.last().is_some_and(|d| d % 2 == 1);
        if half == Some(std::cmp::Ordering::Greater) || half == Some(std::cmp::Ordering::Equal) && odd {
            let mut at = digits.len();
            loop {
                if at == 0 {
                    digits.insert(0, b'1');
                    exponent += 1;
                    break;
                }
                at -= 1;
                if digits[at] < b'9' {
                    digits[at] += 1;
                    break;
                }
                digits[at] = b'0';
            }
        }
        let digits = String::from_utf8(digits).unwrap();
        let digits = digits.trim_end_matches('0');
        let sign = if x.is_sign_negative() { "-" } else { "" };
        if exponent < -4 || exponent >= precision as i32 {
            let (first, rest) = digits.split_at(1);
            let point = if rest.is_empty() { "" } else { "." };
            return format!("{sign}{first}{point}{rest}e{}{:03}", if exponent < 0 { '-' } else { '+' }, exponent.abs());
        }
        if exponent < 0 {
            return format!("{sign}0.{}{digits}", "0".repeat((-1 - exponent) as usize));
        }
        let whole = exponent as usize + 1;
        if digits.len() <= whole { format!("{sign}{digits:0<whole$}") } else { format!("{sign}{}.{}", &digits[..whole], &digits[whole..]) }
    }

    #[test]
    fn floating_point_numbers_against_whole_number_arithmetic() {
        assert_eq!((exact(4_335_642.5, 7), exact(-10_276_905.0, 7), exact(0.1, 32)), ("4335642".into(), "-1.02769e+007".into(), "0.10000000000000000555111512312578".into()));
        let check = |x: f64| {
            for (kind, precision) in [(0x0B, 7), (0x0C, 15)] {
                let bytes = if kind == 0x0B { (x as f32).to_le_bytes().to_vec() } else { x.to_le_bytes().to_vec() };
                let value = if kind == 0x0B { x as f32 as f64 } else { x };
                if value.is_finite() && value != 0.0 {
                    assert_eq!(text(kind, &bytes), exact(value, precision), "{value:e}");
                    assert_eq!(item(kind, &bytes), exact(value, 32), "{value:e}");
                }
            }
        };
        // every kind of tie of the two precisions, with an even and an odd digit before it
        for m in (1_000_000..8_388_608).step_by(4001) {
            check(m as f64 + 0.5);
        }
        for m in (10_000_005..16_777_216).step_by(5010) {
            check(m as f64);
        }
        for m in (100_000_000_000_000u64..1_125_899_906_842_624).step_by(1_000_000_000_007) {
            check(m as f64 + 0.5);
        }
        for k in 1..23 {
            // (2m + 1) / 2 / 10^k is a binary fraction when 5^k divides 2m + 1
            let five = 5f64.powi(k);
            for odd in [1.0, 3.0, 5.0, 7.0, 99.0, 101.0, 1023.0, 8191.0, 65_537.0] {
                check(five * odd / 2.0 / 10f64.powi(k));
                check(odd * 2f64.powi(-k));
                check(1.0 + odd * 2f64.powi(-k));
            }
        }
        // the borders of the form with an exponent, and one step on each side of a power of ten
        for e in -45..=40 {
            for x in [format!("1e{e}").parse::<f64>().unwrap(), format!("9.9999995e{e}").parse().unwrap(), format!("9.999999999999995e{e}").parse().unwrap()] {
                for step in [-2i64, -1, 0, 1, 2] {
                    check(f64::from_bits(x.to_bits().wrapping_add_signed(step)));
                    let single = f32::from_bits((x as f32).to_bits().wrapping_add_signed(step as i32));
                    if single.is_finite() {
                        check(single as f64);
                    }
                }
            }
        }
        // any bits: normal, below normal, negative
        let mut seed = 0x9E37_79B9_7F4A_7C15u64;
        for _ in 0..4000 {
            seed ^= seed << 13;
            seed ^= seed >> 7;
            seed ^= seed << 17;
            check(f64::from_bits(seed));
            check(f32::from_bits(seed as u32) as f64);
            check(f64::from_bits(seed & 0x800F_FFFF_FFFF_FFFF));
            check(f32::from_bits(seed as u32 & 0x807F_FFFF) as f64);
        }
    }

    #[test]
    fn a_wrong_size_or_an_unknown_type_is_an_error() {
        let mut out = Vec::new();
        for kind in 0..=255u8 {
            for size in [0, 1, 2, 3, 4, 5, 7, 8, 9, 12, 15, 16, 17] {
                let ok = push_value(&mut out, kind, &vec![1; size], Place::Content).is_ok();
                let expected = match kind {
                    STRING => size % 2 == 0,
                    ANSI_STRING | BINARY => true,
                    0x10 => size == 4 || size == 8,
                    // revision 1, one part: 12 bytes
                    SID => size == 12,
                    _ => fixed_size(kind) == Some(size),
                };
                assert_eq!(ok, expected, "type {kind:02x}, {size} bytes");
            }
        }
        assert!(std::str::from_utf8(&out).is_ok());
    }
}
