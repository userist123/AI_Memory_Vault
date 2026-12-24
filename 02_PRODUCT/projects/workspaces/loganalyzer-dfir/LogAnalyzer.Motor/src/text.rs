//! Text of the log as escaped UTF-8. A character XML 1.0 forbids (C0 controls other than tab, LF and CR, U+FFFE, U+FFFF, half of a
//! surrogate pair) is written as `_`, one for each UTF-16 unit: that is what Windows Server 2025 writes.

/// Where the text goes: attribute values are written between apostrophes. Windows Server 2025 escapes `>` in the text of an element and
/// leaves it as it is in an attribute (`Name='pSubStatus->PrimaryBlobUnsealStatus'`); XML allows both.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Place {
    Content,
    Attribute,
}

/// Longest output for one UTF-16 unit or one ANSI byte (`&apos;`).
pub const MAX_BYTES_PER_UNIT: usize = 6;

const FORBIDDEN: u8 = b'_';

/// Sixteen units that need no escape, as bytes. Written so that the compiler can do it without branches. `third` = what is escaped at this
/// place besides `&` and `<`.
#[inline(always)]
fn plain_block(units: &[[u8; 2]; 16], third: u16) -> Option<[u8; 16]> {
    let mut bytes = [0; 16];
    let mut other = 0;
    for (byte, unit) in bytes.iter_mut().zip(units) {
        let u = u16::from_le_bytes(*unit);
        other |= (u.wrapping_sub(0x20) > 0x5E) as u16
            | (u == b'&' as u16) as u16
            | (u == b'<' as u16) as u16
            | (u == third) as u16;
        *byte = u as u8;
    }
    (other == 0).then_some(bytes)
}

/// Appends UTF-16LE text up to its first NUL (Windows ends the text there too); an odd last byte is left out.
pub fn push_utf16(out: &mut Vec<u8>, text: &[u8], place: Place) {
    let third = if place == Place::Attribute { b'\'' } else { b'>' } as u16;
    let units = text.as_chunks::<2>().0;
    let mut at = 0;
    while at < units.len() {
        while let Some(block) = units[at..].first_chunk::<16>() {
            let Some(bytes) = plain_block(block, third) else { break };
            out.extend_from_slice(&bytes);
            at += 16;
        }
        let stop = units.len().min(at + 16);
        while at < stop {
            let unit = u16::from_le_bytes(units[at]);
            at += 1;
            if unit < 0x80 {
                if unit == 0 {
                    return;
                }
                push_ascii(out, unit as u8, place);
            } else {
                match unit {
                    0xD800..=0xDFFF => {
                        let low = units.get(at).map(|u| u16::from_le_bytes(*u)).filter(|l| (0xDC00..=0xDFFF).contains(l));
                        match low {
                            Some(low) if unit < 0xDC00 => {
                                at += 1;
                                let c = 0x10000 + ((unit as u32 - 0xD800) << 10) + (low as u32 - 0xDC00);
                                push_char(out, char::from_u32(c).unwrap_or('_'));
                            }
                            _ => out.push(FORBIDDEN),
                        }
                    }
                    0xFFFE | 0xFFFF => out.push(FORBIDDEN),
                    _ => push_char(out, char::from_u32(unit as u32).unwrap_or('_')),
                }
            }
        }
    }
}

/// Appends 8-bit text up to its first NUL. Windows widens each byte to the character with the same number (ISO 8859-1), whatever
/// the code page of the station; seen on Windows Server 2025 for all bytes from 0x80 to 0xFF.
pub fn push_ansi(out: &mut Vec<u8>, text: &[u8], place: Place) {
    for &byte in text {
        match byte {
            0 => return,
            1..0x80 => push_ascii(out, byte, place),
            _ => push_char(out, byte as char),
        }
    }
}

/// Appends the text of a character data section, which cannot escape anything: `]]>` is divided between two sections.
pub fn push_cdata(out: &mut Vec<u8>, text: &[u8]) {
    out.extend_from_slice(b"<![CDATA[");
    let start = out.len();
    let units = text.as_chunks::<2>().0;
    for c in char::decode_utf16(units.iter().map(|u| u16::from_le_bytes(*u))) {
        let c = match c {
            Ok('\0') => break,
            Ok(c) if allowed(c) => c,
            _ => FORBIDDEN as char,
        };
        if c == '>' && out[start..].ends_with(b"]]") {
            out.extend_from_slice(b"]]><![CDATA[");
        }
        push_char(out, c);
    }
    out.extend_from_slice(b"]]>");
}

#[inline]
fn push_ascii(out: &mut Vec<u8>, byte: u8, place: Place) {
    match byte {
        b'&' => out.extend_from_slice(b"&amp;"),
        b'<' => out.extend_from_slice(b"&lt;"),
        b'>' if place == Place::Content => out.extend_from_slice(b"&gt;"),
        b'\'' if place == Place::Attribute => out.extend_from_slice(b"&apos;"),
        b'\t' | b'\n' | b'\r' | 0x20.. => out.push(byte),
        _ => out.push(FORBIDDEN),
    }
}

/// As it is, or `_` for a character that XML forbids.
pub fn push_escaped(out: &mut Vec<u8>, c: char, place: Place) {
    match c {
        '\0'..='\x7F' => push_ascii(out, c as u8, place),
        c if allowed(c) => push_char(out, c),
        _ => out.push(FORBIDDEN),
    }
}

fn push_char(out: &mut Vec<u8>, c: char) {
    out.extend_from_slice(c.encode_utf8(&mut [0; 4]).as_bytes());
}

/// `Char` of XML 1.0.
pub fn allowed(c: char) -> bool {
    matches!(c, '\t' | '\n' | '\r' | ' '..='\u{D7FF}' | '\u{E000}'..='\u{FFFD}' | '\u{10000}'..)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn utf16(units: &[u16], place: Place) -> String {
        let bytes: Vec<u8> = units.iter().flat_map(|u| u.to_le_bytes()).collect();
        let mut out = Vec::new();
        push_utf16(&mut out, &bytes, place);
        String::from_utf8(out).unwrap()
    }

    /// The plain definition, to compare the fast one with.
    fn expected(units: &[u16], place: Place) -> String {
        let end = units.iter().position(|&u| u == 0).unwrap_or(units.len());
        char::decode_utf16(units[..end].iter().copied())
            .map(|c| match c {
                Ok('&') => "&amp;".into(),
                Ok('<') => "&lt;".into(),
                Ok('>') if place == Place::Content => "&gt;".into(),
                Ok('\'') if place == Place::Attribute => "&apos;".into(),
                Ok(c) if allowed(c) => c.to_string(),
                _ => "_".into(),
            })
            .collect()
    }

    #[test]
    fn every_unit_at_every_place_of_a_block() {
        for unit in 0..=u16::MAX {
            let units = [b'a' as u16, unit, b'b' as u16];
            assert_eq!(utf16(&units, Place::Content), expected(&units, Place::Content), "{unit:04x}");
        }
        for special in [0, 1, 9, 10, 13, 0x1F, 0x20, 0x22, 0x26, 0x27, 0x3C, 0x3E, 0x7E, 0x7F, 0x80, 0x9F, 0xE9, 0x219, 0x20AC, 0xD7FF, 0xD800, 0xDBFF, 0xDC00, 0xDFFF, 0xE000, 0xFFFD, 0xFFFE, 0xFFFF] {
            for length in 1..50 {
                for at in 0..length {
                    let mut units = vec![b'x' as u16; length];
                    units[at] = special;
                    for place in [Place::Content, Place::Attribute] {
                        assert_eq!(utf16(&units, place), expected(&units, place), "{special:04x} at {at} of {length}");
                    }
                }
            }
        }
    }

    /// What Windows Server 2025 wrote for these texts.
    #[test]
    fn an_attribute_keeps_the_sign_that_an_element_escapes() {
        let units: Vec<u16> = "pSubStatus->PrimaryBlobUnsealStatus".encode_utf16().collect();
        assert_eq!(utf16(&units, Place::Attribute), "pSubStatus->PrimaryBlobUnsealStatus");
        assert_eq!(utf16(&units, Place::Content), "pSubStatus-&gt;PrimaryBlobUnsealStatus");
        let ansi = |place| {
            let mut out = Vec::new();
            push_ansi(&mut out, b"a>'<&", place);
            String::from_utf8(out).unwrap()
        };
        assert_eq!((ansi(Place::Attribute), ansi(Place::Content)), ("a>&apos;&lt;&amp;".into(), "a&gt;'&lt;&amp;".into()));
    }

    #[test]
    fn surrogates() {
        let pair: Vec<u16> = "😀".encode_utf16().collect();
        assert_eq!(utf16(&pair, Place::Content), "😀");
        assert_eq!(utf16(&[pair[1], pair[0]], Place::Content), "__");
        assert_eq!(utf16(&[pair[0]], Place::Content), "_");
        assert_eq!(utf16(&[pair[0], pair[0], pair[1]], Place::Content), "_😀");
        // a pair on both sides of the end of a block
        for before in 0..40 {
            let mut units = vec![b'x' as u16; before];
            units.extend(&pair);
            units.extend([b'y' as u16; 20]);
            assert_eq!(utf16(&units, Place::Content), expected(&units, Place::Content));
        }
    }

    #[test]
    fn ansi_bytes_keep_their_number() {
        let mut out = Vec::new();
        push_ansi(&mut out, b"caf\xE9 \x80\x9F<'\x01\0rest", Place::Content);
        assert_eq!(String::from_utf8(out).unwrap(), "café \u{80}\u{9F}&lt;'_");
    }

    #[test]
    fn a_section_cannot_be_closed_from_inside() {
        let write = |s: &str| {
            let bytes: Vec<u8> = s.encode_utf16().flat_map(|u| u.to_le_bytes()).collect();
            let mut out = Vec::new();
            push_cdata(&mut out, &bytes);
            String::from_utf8(out).unwrap()
        };
        assert_eq!(write("x < y & z"), "<![CDATA[x < y & z]]>");
        assert_eq!(write("a]]>b"), "<![CDATA[a]]]]><![CDATA[>b]]>");
        assert_eq!(write("]]]>\u{1}"), "<![CDATA[]]]]]><![CDATA[>_]]>");
        assert_eq!(write("]>]]"), "<![CDATA[]>]]]]>");
        assert_eq!(write(">"), "<![CDATA[>]]>");
    }
}
