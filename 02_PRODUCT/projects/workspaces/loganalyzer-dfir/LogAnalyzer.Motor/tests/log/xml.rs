//! Is a text one well-formed XML element, as an XML 1.0 reader wants it? Small and strict: it knows what the engine writes and nothing more.

/// The reason why not, or `Ok`.
pub fn check(text: &str) -> Result<(), String> {
    if let Some(c) = text.chars().find(|&c| !loganalyzer_motor::text::allowed(c)) {
        return Err(format!("the character {c:?} is forbidden"));
    }
    let mut open: Vec<&str> = Vec::new();
    let mut roots = 0;
    let mut rest = text;
    while !rest.is_empty() {
        let Some(after) = rest.strip_prefix('<') else {
            let end = rest.find('<').unwrap_or(rest.len());
            let (part, next) = rest.split_at(end);
            if open.is_empty() {
                return Err(format!("text outside the root element: {part:?}"));
            }
            if part.contains("]]>") {
                return Err("]]> in a text".into());
            }
            references(part)?;
            rest = next;
            continue;
        };
        if let Some(section) = after.strip_prefix("![CDATA[") {
            let end = section.find("]]>").ok_or("a section without end")?;
            if open.is_empty() {
                return Err("a section outside the root element".into());
            }
            rest = &section[end + 3..];
        } else if let Some(instruction) = after.strip_prefix('?') {
            let end = instruction.find("?>").ok_or("an instruction without end")?;
            name(instruction[..end].split(' ').next().unwrap_or(""))?;
            rest = &instruction[end + 2..];
        } else if let Some(end_tag) = after.strip_prefix('/') {
            let (end, next) = end_tag.split_once('>').ok_or("an end tag without end")?;
            if open.pop() != Some(end) {
                return Err(format!("the end tag {end:?} closes nothing"));
            }
            rest = next;
        } else {
            let end = after.find([' ', '/', '>']).ok_or("a start tag without end")?;
            let element = &after[..end];
            name(element)?;
            rest = &after[end..];
            let mut attributes: Vec<&str> = Vec::new();
            while let Some(attribute) = rest.strip_prefix(' ') {
                let (key, value) = attribute.split_once("='").ok_or("an attribute without a value")?;
                name(key)?;
                if attributes.contains(&key) {
                    return Err(format!("the attribute {key:?} appears twice"));
                }
                attributes.push(key);
                let (value, next) = value.split_once('\'').ok_or("an attribute without end")?;
                if value.contains('<') {
                    return Err("< in an attribute".into());
                }
                references(value)?;
                rest = next;
            }
            if open.is_empty() {
                roots += 1;
            }
            if let Some(next) = rest.strip_prefix("/>") {
                rest = next;
            } else {
                rest = rest.strip_prefix('>').ok_or_else(|| format!("a start tag that is not closed: {:?}", rest.chars().take(20).collect::<String>()))?;
                open.push(element);
            }
        }
    }
    match (open.last(), roots) {
        (Some(element), _) => Err(format!("{element:?} is not closed")),
        (None, 1) => Ok(()),
        (None, n) => Err(format!("{n} root elements")),
    }
}

fn name(name: &str) -> Result<(), String> {
    let start = |c: char| c.is_alphabetic() || c == '_';
    let part = |p: &str| p.starts_with(start) && p.chars().all(|c| start(c) || c.is_ascii_digit() || c == '-' || c == '.');
    if name.split(':').count() <= 2 && name.split(':').all(part) { Ok(()) } else { Err(format!("{name:?} is no name")) }
}

fn references(text: &str) -> Result<(), String> {
    for part in text.split('&').skip(1) {
        let Some((reference, _)) = part.split_once(';') else { return Err("& without ;".into()) };
        let number = reference.strip_prefix('#').and_then(|n| n.parse::<u32>().ok()).and_then(char::from_u32);
        if !matches!(reference, "amp" | "lt" | "gt" | "apos" | "quot") && !number.is_some_and(loganalyzer_motor::text::allowed) {
            return Err(format!("the reference {reference:?}"));
        }
    }
    Ok(())
}
