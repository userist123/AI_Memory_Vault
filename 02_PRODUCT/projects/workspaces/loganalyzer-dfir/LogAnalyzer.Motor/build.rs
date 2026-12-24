//! The version information and the manifest of `LogAnalyzer.Motor.exe`: a Windows resource file (`.res`) written by hand, without a crate and
//! without a resource compiler. Only for the MSVC target; its linker takes the file as it is.

use std::env;
use std::fs;
use std::path::PathBuf;

const RT_VERSION: u16 = 16;
const RT_MANIFEST: u16 = 24;

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    if env::var("CARGO_CFG_TARGET_ENV").as_deref() != Ok("msvc") {
        return;
    }
    let number = |name: &str| env::var(name).ok().and_then(|n| n.parse::<u16>().ok()).expect("the version of the crate");
    let version = [number("CARGO_PKG_VERSION_MAJOR"), number("CARGO_PKG_VERSION_MINOR"), number("CARGO_PKG_VERSION_PATCH"), 0];

    // a .res file starts with an empty entry
    let mut res = entry(0, 0, 0, &[]);
    res.extend(entry(RT_VERSION, 1, 0x0418, &version_info(version)));
    res.extend(entry(RT_MANIFEST, 1, 0, manifest(version).as_bytes()));
    let path = PathBuf::from(env::var_os("OUT_DIR").expect("OUT_DIR")).join("motor.res");
    fs::write(&path, res).expect("the resource file");
    println!("cargo:rustc-link-arg-bins={}", path.display());
    // the manifest is in the resource file
    println!("cargo:rustc-link-arg-bins=/MANIFEST:NO");
}

fn text(version: [u16; 4]) -> String {
    version.map(|n| n.to_string()).join(".")
}

/// Asks for no rights; knows Windows 10 and 11 (one identifier for both) and paths longer than 260 characters.
fn manifest(version: [u16; 4]) -> String {
    format!(
        r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity version="{}" name="LogAnalyzer.Motor"/>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
    <security>
      <requestedPrivileges>
        <requestedExecutionLevel level="asInvoker" uiAccess="false"/>
      </requestedPrivileges>
    </security>
  </trustInfo>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
    <application>
      <supportedOS Id="{{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}}"/>
    </application>
  </compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3">
    <windowsSettings>
      <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
    </windowsSettings>
  </application>
</assembly>
"#,
        text(version)
    )
}

/// RESOURCEHEADER and its data, both aligned to 4 bytes. Types and names are numbers.
fn entry(kind: u16, name: u16, language: u16, data: &[u8]) -> Vec<u8> {
    let mut b = Vec::new();
    b.extend((data.len() as u32).to_le_bytes());
    b.extend(32u32.to_le_bytes());
    for number in [0xFFFF, kind, 0xFFFF, name] {
        b.extend(number.to_le_bytes());
    }
    b.extend(0u32.to_le_bytes());
    // the flags that a resource compiler sets, but for the empty entry: MOVEABLE | PURE
    b.extend((if kind == 0 { 0u16 } else { 0x30 }).to_le_bytes());
    b.extend(language.to_le_bytes());
    b.extend([0; 8]);
    b.extend(data);
    align(&mut b);
    b
}

fn align(b: &mut Vec<u8>) {
    b.resize(b.len().next_multiple_of(4), 0);
}

/// A block of VERSIONINFO: length, length of the value, kind (1 = text), key, value, blocks inside.
fn block(key: &str, is_text: bool, value: &[u8], inside: &[Vec<u8>]) -> Vec<u8> {
    let value_length = if is_text { value.len() / 2 } else { value.len() };
    let mut b = vec![0, 0];
    b.extend((value_length as u16).to_le_bytes());
    b.extend((is_text as u16).to_le_bytes());
    b.extend(wide(key));
    align(&mut b);
    b.extend(value);
    for block in inside {
        align(&mut b);
        b.extend(block);
    }
    let length = (b.len() as u16).to_le_bytes();
    b[..2].copy_from_slice(&length);
    b
}

/// UTF-16 with its NUL.
fn wide(text: &str) -> Vec<u8> {
    text.encode_utf16().chain([0]).flat_map(u16::to_le_bytes).collect()
}

fn version_info(version: [u16; 4]) -> Vec<u8> {
    let [major, minor, patch, build] = version.map(u32::from);
    let mut fixed = Vec::new();
    let (high, low) = (major << 16 | minor, patch << 16 | build);
    // signature, version of the structure, version of the file and of the product, valid flags, flags,
    // VOS_NT_WINDOWS32, VFT_APP, no subtype, no date
    for n in [0xFEEF_04BDu32, 0x0001_0000, high, low, high, low, 0x3F, 0, 0x0004_0004, 1, 0, 0, 0] {
        fixed.extend(n.to_le_bytes());
    }
    let strings = [
        ("CompanyName", "LogAnalyzer".to_string()),
        ("FileDescription", "LogAnalyzer: motorul de citire a jurnalelor".to_string()),
        ("FileVersion", text(version)),
        ("InternalName", "LogAnalyzer.Motor".to_string()),
        ("OriginalFilename", "LogAnalyzer.Motor.exe".to_string()),
        ("ProductName", "LogAnalyzer DFIR".to_string()),
        ("ProductVersion", text(version)),
    ];
    let strings: Vec<_> = strings.iter().map(|(key, value)| block(key, true, &wide(value), &[])).collect();
    // Romanian, UTF-16
    let table = block("041804B0", true, &[], &strings);
    let translation = block("Translation", false, &[0x18, 0x04, 0xB0, 0x04], &[]);
    block("VS_VERSION_INFO", false, &fixed, &[block("StringFileInfo", true, &[], &[table]), block("VarFileInfo", true, &[], &[translation])])
}
