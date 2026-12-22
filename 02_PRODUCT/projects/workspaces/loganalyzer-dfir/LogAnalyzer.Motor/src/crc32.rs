//! CRC-32 (IEEE 802.3, reflected), sixteen bytes at a time.

const fn tables() -> [[u32; 256]; 16] {
    let mut t = [[0u32; 256]; 16];
    let mut i = 0;
    while i < 256 {
        let mut c = i as u32;
        let mut k = 0;
        while k < 8 {
            c = if c & 1 != 0 { 0xEDB8_8320 ^ (c >> 1) } else { c >> 1 };
            k += 1;
        }
        t[0][i] = c;
        i += 1;
    }
    let mut n = 1;
    while n < 16 {
        let mut i = 0;
        while i < 256 {
            let c = t[n - 1][i];
            t[n][i] = (c >> 8) ^ t[0][(c & 0xFF) as usize];
            i += 1;
        }
        n += 1;
    }
    t
}

static T: [[u32; 256]; 16] = tables();

/// The CRC-32 of the parts, one after the other.
pub fn crc32(parts: &[&[u8]]) -> u32 {
    let mut crc = u32::MAX;
    for part in parts {
        let (blocks, tail) = part.as_chunks::<16>();
        for b in blocks {
            let x = u32::from_le_bytes([b[0], b[1], b[2], b[3]]) ^ crc;
            crc = T[15][(x & 0xFF) as usize]
                ^ T[14][(x >> 8 & 0xFF) as usize]
                ^ T[13][(x >> 16 & 0xFF) as usize]
                ^ T[12][(x >> 24) as usize]
                ^ T[11][b[4] as usize]
                ^ T[10][b[5] as usize]
                ^ T[9][b[6] as usize]
                ^ T[8][b[7] as usize]
                ^ T[7][b[8] as usize]
                ^ T[6][b[9] as usize]
                ^ T[5][b[10] as usize]
                ^ T[4][b[11] as usize]
                ^ T[3][b[12] as usize]
                ^ T[2][b[13] as usize]
                ^ T[1][b[14] as usize]
                ^ T[0][b[15] as usize];
        }
        for &b in tail {
            crc = (crc >> 8) ^ T[0][((crc ^ b as u32) & 0xFF) as usize];
        }
    }
    !crc
}

#[cfg(test)]
mod tests {
    use super::crc32;

    #[test]
    fn known_values() {
        assert_eq!(crc32(&[b"123456789"]), 0xCBF4_3926);
        assert_eq!(crc32(&[b""]), 0);
        // longer than one block, whole and split at every place
        let data: Vec<u8> = (0..200u32).map(|i| (i * 7 + 3) as u8).collect();
        let slow = |d: &[u8]| {
            let mut c = u32::MAX;
            for &b in d {
                c ^= b as u32;
                for _ in 0..8 {
                    c = if c & 1 != 0 { 0xEDB8_8320 ^ (c >> 1) } else { c >> 1 };
                }
            }
            !c
        };
        let expected = slow(&data);
        for cut in 0..data.len() {
            assert_eq!(crc32(&[&data[..cut], &data[cut..]]), expected, "split at {cut}");
        }
    }
}
