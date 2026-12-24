//! Names of elements, attributes, entities and processing instructions: they go into the markup as they are, so a name that XML does not
//! allow (`a><b`) is refused, never written.

use crate::container::u16_at;

/// Letters outside ASCII that the XML reader of .NET accepts at every place of a name (XML 1.0, fourth edition). The scripts it
/// accepts besides these are left out: a record with such a name is reported, not guessed.
static LETTERS: [(u16, u16); 40] = [
    (0x00C0, 0x00D6),
    (0x00D8, 0x00F6),
    (0x00F8, 0x0131),
    (0x0134, 0x013E),
    (0x0141, 0x0148),
    (0x014A, 0x017E),
    (0x0180, 0x01C3),
    (0x01CD, 0x01F0),
    (0x01FA, 0x0217),
    (0x0250, 0x02A8),
    (0x0388, 0x038A),
    (0x038E, 0x03A1),
    (0x03A3, 0x03CE),
    (0x0401, 0x040C),
    (0x040E, 0x044F),
    (0x0451, 0x045C),
    (0x045E, 0x0481),
    (0x0490, 0x04C4),
    (0x0531, 0x0556),
    (0x0561, 0x0586),
    (0x05D0, 0x05EA),
    (0x0621, 0x063A),
    (0x0641, 0x064A),
    (0x0671, 0x06B7),
    (0x0905, 0x0939),
    (0x0E01, 0x0E2E),
    (0x10A0, 0x10C5),
    (0x10D0, 0x10F6),
    (0x1E00, 0x1E9B),
    (0x1EA0, 0x1EF9),
    (0x1F00, 0x1F15),
    (0x1F18, 0x1F1D),
    (0x1F20, 0x1F45),
    (0x1F48, 0x1F4D),
    (0x1F50, 0x1F57),
    (0x3041, 0x3094),
    (0x30A1, 0x30FA),
    (0x3105, 0x312C),
    (0x4E00, 0x9FA5),
    (0xAC00, 0xD7A3),
];

fn starts(unit: u16) -> bool {
    match unit {
        0..0x80 => matches!(unit as u8, b'A'..=b'Z' | b'a'..=b'z' | b'_'),
        _ => LETTERS.binary_search_by(|&(first, last)| if last < unit { std::cmp::Ordering::Less } else if first > unit { std::cmp::Ordering::Greater } else { std::cmp::Ordering::Equal }).is_ok(),
    }
}

fn continues(unit: u16) -> bool {
    starts(unit) || matches!(unit, 0x2D | 0x2E | 0x30..=0x39)
}

/// A name of the chunk: next name with the same hash (4 bytes), hash (2), number of UTF-16 units (2), the units, NUL.
pub struct Name<'a> {
    units: &'a [[u8; 2]],
    /// Where the bytes after the name are.
    pub end: usize,
}

/// The name at `at`, if all of it is in the chunk.
pub fn read(chunk: &[u8], at: usize) -> Option<Name<'_>> {
    let count = u16_at(chunk, at.checked_add(6)?)? as usize;
    let start = at + 8;
    let units = chunk.get(start..start + count * 2)?.as_chunks::<2>().0;
    Some(Name { units, end: start + count * 2 + 2 })
}

impl Name<'_> {
    pub fn is(&self, text: &str) -> bool {
        self.units.iter().map(|u| u16::from_le_bytes(*u)).eq(text.encode_utf16())
    }

    /// Appends the name; false (and nothing useful in `out`) when XML does not allow it. At most one colon, between two names.
    #[must_use]
    pub fn push(&self, out: &mut Vec<u8>) -> bool {
        let mut first = true;
        let mut colons = 0;
        for unit in self.units {
            let unit = u16::from_le_bytes(*unit);
            if unit == b':' as u16 {
                if first || colons == 1 {
                    return false;
                }
                colons += 1;
                first = true;
                out.push(b':');
                continue;
            }
            if !(if first { starts(unit) } else { continues(unit) }) {
                return false;
            }
            first = false;
            if unit < 0x80 {
                out.push(unit as u8);
            } else if let Some(c) = char::from_u32(unit as u32) {
                out.extend_from_slice(c.encode_utf8(&mut [0; 4]).as_bytes());
            }
        }
        !first
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn write(name: &str) -> Option<String> {
        let units: Vec<u16> = name.encode_utf16().collect();
        let mut b = vec![0; 6];
        b.extend((units.len() as u16).to_le_bytes());
        b.extend(units.iter().flat_map(|u| u.to_le_bytes()));
        b.extend([0, 0]);
        let read = read(&b, 0).unwrap();
        assert_eq!(read.end, b.len());
        let mut out = Vec::new();
        read.push(&mut out).then(|| String::from_utf8(out).unwrap())
    }

    #[test]
    fn names_xml_allows() {
        for name in ["Data", "xmlns", "xmlns:auto-ns3", "_a.b-1", "Größe", "Имя", "時刻", "ăâîşţ"] {
            assert_eq!(write(name).as_deref(), Some(name));
        }
    }

    #[test]
    fn names_that_would_break_the_markup() {
        for name in ["", "a b", "a>b", "a/", "1a", "-a", ".a", ":a", "a:", "a:b:c", "a::b", "a='", "a\0", "\0", "a&b", "a\u{2028}", "\u{FFFF}", "😀", "a\u{D7}", "a:1"] {
            assert_eq!(write(name), None, "{name:?}");
        }
    }

    #[test]
    fn a_name_that_does_not_fit_is_not_read() {
        let mut b = vec![0; 20];
        b[6] = 6;
        assert!(read(&b, 0).is_some());
        b[6] = 7;
        assert!(read(&b, 0).is_none());
        assert!(read(&b, 13).is_none());
        assert!(read(&b, usize::MAX).is_none());
        assert!(read(&b, usize::MAX - 5).is_none());
    }

    #[test]
    fn the_letters_are_in_order() {
        assert!(LETTERS.iter().all(|r| r.0 <= r.1));
        assert!(LETTERS.windows(2).all(|w| w[0].1 < w[1].0));
    }
}
