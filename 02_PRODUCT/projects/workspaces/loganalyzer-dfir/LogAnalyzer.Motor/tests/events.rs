//! From the binary XML of a whole record to its text: every value type, arrays, optional values, nested XML, escapes.
mod log;

use log::*;

fn event_data(nodes: Vec<Node>) -> Vec<Node> {
    let mut e = element("EventData");
    for node in nodes {
        e = e.with(node);
    }
    vec![Node::Element(e)]
}

/// The text of one value as the whole content of `<Data>`.
fn value(kind: u8, bytes: &[u8]) -> Result<String, Problem> {
    let xml = data_xml(event_data(vec![Node::Element(element("Data").value(DATA, kind & !ARRAY))]), &[(kind, bytes.to_vec())])?;
    Ok(xml.strip_prefix("<EventData>").unwrap().strip_suffix("</EventData>").unwrap().to_string())
}

/// The same value in an attribute.
fn attribute(kind: u8, bytes: &[u8]) -> Result<String, Problem> {
    let xml = data_xml(vec![Node::Element(element("D").attribute("a", Node::Value(DATA, kind)))], &[(kind, bytes.to_vec())])?;
    Ok(xml.strip_prefix("<D a='").unwrap().strip_suffix("'/>").unwrap().to_string())
}

fn code(result: Result<String, Problem>) -> u8 {
    let problem = result.expect_err("a problem");
    assert_eq!((problem.chunk, problem.offset, problem.first, problem.last), (0, 512, 77, 77));
    problem.code
}

#[test]
fn a_whole_event_as_windows_writes_it() {
    let mut chunk = Chunk::new(1);
    let mut full = system(5);
    full[1] = (GUID, vec![1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]);
    full[4] = (UINT16, 16384u16.to_le_bytes().to_vec());
    let body = event(event_data(vec![data("SubjectUserSid", DATA, SID), data("Empty", DATA + 1, STRING)]));
    let values = [(SID, sid(&[18])), string("")];
    chunk.record(5, 1, &body, &[full.as_slice(), &values].concat());
    // the same template, the optional values are null
    chunk.record(6, 1, &body, &[system(6).as_slice(), &values].concat());
    let answer = read_chunk(&chunk.finish());
    let data = "<EventData><Data Name='SubjectUserSid'>S-1-5-18</Data><Data Name='Empty'></Data></EventData></Event>";
    let expected = before_data(5).replace("<EventID>", "<EventID Qualifiers='16384'>").replace("<Correlation/>", "<Correlation ActivityID='{04030201-0605-0807-090a-0b0c0d0e0f10}'/>");
    assert_eq!(answer.records[0].xml, expected + data);
    assert_eq!(answer.records[1].xml, before_data(6) + data);
    assert_eq!((answer.ids(), answer.codes()), (vec![5, 6], vec![]));
    assert_eq!((answer.records[0].written, answer.records[0].chunk, answer.records[0].offset), (TIME, 0, 512));
    assert!(answer.records[1].offset > 512);
}

fn single_values() -> Vec<(u8, Vec<u8>, &'static str)> {
    vec![
        (INT8, vec![0x80], "-128"),
        (UINT8, vec![0xFF], "255"),
        (INT16, (-2i16).to_le_bytes().to_vec(), "-2"),
        (UINT16, 65535u16.to_le_bytes().to_vec(), "65535"),
        (INT32, i32::MIN.to_le_bytes().to_vec(), "-2147483648"),
        (UINT32, u32::MAX.to_le_bytes().to_vec(), "4294967295"),
        (INT64, i64::MIN.to_le_bytes().to_vec(), "-9223372036854775808"),
        (UINT64, u64::MAX.to_le_bytes().to_vec(), "18446744073709551615"),
        (FLOAT, 1.5f32.to_le_bytes().to_vec(), "1.5"),
        (DOUBLE, (-0.1f64).to_le_bytes().to_vec(), "-0.1"),
        (BOOL, 1u32.to_le_bytes().to_vec(), "true"),
        (BOOL, 0u32.to_le_bytes().to_vec(), "false"),
        (BINARY, vec![0, 0xAB, 0xFF], "00ABFF"),
        (GUID, vec![0xAB; 16], "{abababab-abab-abab-abab-abababababab}"),
        (SIZE_T, 0x1234u32.to_le_bytes().to_vec(), "0x1234"),
        (SIZE_T, 0x7FF6_0000_1234u64.to_le_bytes().to_vec(), "0x7ff600001234"),
        (FILETIME, TIME.to_le_bytes().to_vec(), "2023-01-01T10:00:00.1234567Z"),
        (SYSTEMTIME, [2024u16, 2, 4, 29, 23, 59, 58, 7].iter().flat_map(|n| n.to_le_bytes()).collect(), "2024-02-29T23:59:58.0070000Z"),
        (SID, sid(&[32, 544]), "S-1-5-32-544"),
        (HEX32, 0xC000_006Du32.to_le_bytes().to_vec(), "0xc000006d"),
        (HEX64, 0x3E7u64.to_le_bytes().to_vec(), "0x3e7"),
        (STRING, units("a b"), "a b"),
        (ANSI, b"a b".to_vec(), "a b"),
    ]
}

#[test]
fn every_value_type_in_an_element_and_in_an_attribute() {
    for (kind, bytes, expected) in single_values() {
        assert_eq!(value(kind, &bytes).unwrap(), format!("<Data>{expected}</Data>"), "type {kind:#x}");
        assert_eq!(attribute(kind, &bytes).unwrap(), expected, "type {kind:#x}");
    }
}

#[test]
fn a_value_of_an_unknown_type_or_a_wrong_size_is_a_problem_not_a_guess() {
    // EvtHandle and EvtXml never stand in a log; what Windows would write for them is not known
    for kind in [EVT_HANDLE, EVT_XML, 0x16, 0x1F, 0x22, 0x24, 0x7F, 0xFF, 0x80, 0xA0, 0xA3] {
        assert_eq!(code(value(kind, &[1; 8])), 3, "type {kind:#x}");
        assert_eq!(code(attribute(kind, &[1; 8])), 3, "type {kind:#x}");
    }
    for (kind, bytes, _) in single_values() {
        if !matches!(kind, STRING | ANSI | BINARY) {
            assert_eq!(code(value(kind, &[bytes.as_slice(), &[1]].concat())), 3, "type {kind:#x} with a byte too many");
            // of a single byte nothing would be left, and that is no value at all
            if bytes.len() > 1 {
                assert_eq!(code(value(kind, &bytes[1..])), 3, "type {kind:#x} with a byte too few");
            }
        }
    }
    assert_eq!(code(value(STRING, b"a\0b")), 3);
}

#[test]
fn a_value_without_bytes_is_no_value() {
    for kind in [NULL, UINT8, UINT32, UINT64, FILETIME, GUID, HEX64, BOOL, STRING, ANSI, BINARY] {
        assert_eq!(value(kind, &[]).unwrap(), "<Data></Data>", "type {kind:#x}");
        assert_eq!(attribute(kind, &[]).unwrap(), "", "type {kind:#x}");
    }
}

#[test]
fn an_array_repeats_the_element() {
    for (kind, bytes, expected) in single_values() {
        if matches!(kind, STRING | ANSI | BINARY | SIZE_T) {
            continue;
        }
        let two = [bytes.as_slice(), &bytes].concat();
        assert_eq!(value(kind | ARRAY, &two).unwrap(), format!("<Data>{expected}</Data><Data>{expected}</Data>").replace("-0.1", "-0.10000000000000000555111512312578"), "type {kind:#x}");
        if bytes.len() > 1 {
            assert_eq!(code(value(kind | ARRAY, &two[..two.len() - 1])), 3, "type {kind:#x} with a cut item");
        }
        assert_eq!(value(kind | ARRAY, &[]).unwrap(), "<Data></Data>", "type {kind:#x} without items");
    }
    assert_eq!(value(STRING | ARRAY, &units("a\0\0b<\0")).unwrap(), "<Data>a</Data><Data></Data><Data>b&lt;</Data>");
    assert_eq!(value(STRING | ARRAY, &units("a\0b")).unwrap(), "<Data>a</Data><Data>b</Data>");
    assert_eq!(value(ANSI | ARRAY, b"a\0b\0").unwrap(), "<Data>a</Data><Data>b</Data>");
    // of these the items cannot be told apart
    for kind in [BINARY, BINXML, SIZE_T] {
        assert_eq!(code(value(kind | ARRAY, &[1; 16])), 3, "type {kind:#x}");
    }
}

#[test]
fn an_array_repeats_the_attributes_and_stays_out_of_what_it_cannot_repeat() {
    let array = (UINT16 | ARRAY, vec![1, 0, 2, 0, 3, 0]);
    let named = element("Data").attribute("Name", text("n")).attribute("Kind", Node::Optional(DATA + 1, STRING)).value(DATA, UINT16);
    let xml = data_xml(vec![Node::Element(named.clone())], &[array.clone(), string("k")]).unwrap();
    assert_eq!(xml, "<Data Name='n' Kind='k'>1</Data><Data Name='n' Kind='k'>2</Data><Data Name='n' Kind='k'>3</Data>");
    let xml = data_xml(vec![Node::Element(named)], &[array.clone(), null()]).unwrap();
    assert_eq!(xml, "<Data Name='n'>1</Data><Data Name='n'>2</Data><Data Name='n'>3</Data>");
    for beside in [element("D").text("x").value(DATA, UINT16), element("D").value(DATA, UINT16).text("x"), element("D").value(DATA, UINT16).value(DATA, UINT16)] {
        assert_eq!(code(data_xml(vec![Node::Element(beside)], &[array.clone()])), 3);
    }
    assert_eq!(code(attribute(array.0, &array.1)), 3);
}

#[test]
fn what_depends_on_a_value_is_left_out_when_the_value_is_null() {
    let nodes = || {
        vec![
            Node::Element(element("A").attribute("x", Node::Optional(DATA, STRING)).attribute("y", Node::Value(DATA, STRING)).attribute_of("z", vec![text("1"), Node::Optional(DATA, STRING)])),
            Node::Element(element("B").depends_on(DATA).child(element("C").value(DATA, STRING))),
            Node::Element(element("D").value(DATA, STRING)),
        ]
    };
    assert_eq!(data_xml(nodes(), &[string("v")]).unwrap(), "<A x='v' y='v' z='1v'/><B><C>v</C></B><D>v</D>");
    assert_eq!(data_xml(nodes(), &[null()]).unwrap(), "<A y='' z='1'/><D></D>");
    // an empty text is a value
    assert_eq!(data_xml(nodes(), &[string("")]).unwrap(), "<A x='' y='' z='1'/><B><C></C></B><D></D>");
    // the type stored with the value counts, not the one in the template
    assert_eq!(data_xml(nodes(), &[(UINT8, vec![7])]).unwrap(), "<A x='7' y='7' z='17'/><B><C>7</C></B><D>7</D>");
    // a number that no value has
    assert_eq!(code(data_xml(nodes(), &[])), 3);
}

/// The data of an event whose value [`DATA`] is binary XML.
fn nested_data(outer: Vec<Node>, write: impl FnOnce(&mut Chunk)) -> Result<String, Problem> {
    let mut chunk = Chunk::new(1);
    chunk.record_nested(77, 1, &event(outer), &system(77), write);
    let mut answer = read_chunk(&chunk.finish());
    match answer.problems.pop() {
        Some(problem) => Err(problem),
        None => {
            xml::check(&answer.records[0].xml).unwrap();
            Ok(answer.records[0].xml.strip_prefix(&before_data(77)).unwrap().strip_suffix("</Event>").unwrap().to_string())
        }
    }
}

#[test]
fn binary_xml_in_a_value_is_rendered_in_place() {
    let user_data = || vec![Node::Element(element("UserData").value(DATA, BINXML))];
    // with a template of its own and with its own values
    let xml = nested_data(user_data(), |c| {
        c.put(&[0x0F, 1, 1, 0]);
        let body = [Node::Element(element("Changed").attribute("xmlns", text("urn:x")).child(element("Who").value(0, STRING)).child(element("N").value(1, UINT32)))];
        c.instance(2, &body, &[string("a&b"), (UINT32, vec![9, 0, 0, 0])]);
        c.put(&[0]);
    });
    assert_eq!(xml.unwrap(), "<UserData><Changed xmlns='urn:x'><Who>a&amp;b</Who><N>9</N></Changed></UserData>");
    // without a template, two elements one after the other
    let xml = nested_data(user_data(), |c| {
        c.put(&[0x0F, 1, 1, 0]);
        c.element(&element("A").attribute("k", text("v")).text("t"), false);
        c.element(&element("B"), false);
        c.put(&[0]);
    });
    assert_eq!(xml.unwrap(), "<UserData><A k='v'>t</A><B/></UserData>");
    // a value of the outer record cannot be named from inside
    let xml = nested_data(user_data(), |c| {
        c.put(&[0x0F, 1, 1, 0]);
        c.instance(2, &[Node::Element(element("A").value(3, STRING))], &[string("x")]);
    });
    assert_eq!(code(xml), 3);
    // nothing in it
    assert_eq!(nested_data(user_data(), |c| c.put(&[0x0F, 1, 1, 0, 0])).unwrap(), "<UserData></UserData>");
}

#[test]
fn a_record_is_one_element() {
    let one = Node::Element(element("Event"));
    for (body, expected) in [(vec![one.clone()], 0), (vec![one.clone(), one.clone()], 3), (vec![], 3), (vec![Node::Element(element("Event").depends_on(0))], 3)] {
        let mut chunk = Chunk::new(1);
        chunk.record(1, 1, &body, &[null()]);
        assert_eq!(read_chunk(&chunk.finish()).codes(), if expected == 0 { vec![] } else { vec![expected] }, "{body:?}");
    }
}

#[test]
fn markup_in_texts_and_values_is_escaped() {
    let hostile = "<b a='1' c=\"2\">&amp;]]></b>";
    let nodes = vec![Node::Element(element("D").attribute("a", Node::Value(DATA, STRING)).attribute("b", text(hostile)).value(DATA, STRING).text(hostile))];
    let in_attribute = "&lt;b a=&apos;1&apos; c=\"2\">&amp;amp;]]>&lt;/b>";
    let in_element = "&lt;b a='1' c=\"2\"&gt;&amp;amp;]]&gt;&lt;/b&gt;";
    assert_eq!(data_xml(nodes, &[string(hostile)]).unwrap(), format!("<D a='{in_attribute}' b='{in_attribute}'>{in_element}{in_element}</D>"));
    assert_eq!(value(ANSI, hostile.as_bytes()).unwrap(), format!("<Data>{in_element}</Data>"));
}

/// Where the first comparison with a real Windows (Server 2025) found the engine different: these are the texts of Windows.
#[test]
fn what_windows_wrote_where_the_engine_once_differed() {
    let nodes = event_data(vec![data("pSubStatus->PrimaryBlobUnsealStatus", DATA, UINT32), data("a", DATA + 1, FLOAT), data("b", DATA + 2, FLOAT), data("script", DATA + 3, STRING)]);
    let float = |x: f32| (FLOAT, x.to_le_bytes().to_vec());
    let values = [(UINT32, 1u32.to_le_bytes().to_vec()), float(4_335_642.5), float(10_276_905.0), string("2>&1")];
    let expected = "<Data Name='pSubStatus->PrimaryBlobUnsealStatus'>1</Data><Data Name='a'>4335642</Data><Data Name='b'>1.02769e+007</Data><Data Name='script'>2&gt;&amp;1</Data>";
    assert_eq!(data_xml(nodes, &values).unwrap(), format!("<EventData>{expected}</EventData>"));
}

#[test]
fn entities_characters_sections_and_instructions() {
    let nodes = vec![Node::Element(
        element("D")
            .attribute_of("a", vec![Node::Entity("apos".into()), Node::Entity("quot".into()), Node::Character(65), Node::Entity("lt".into())])
            .with(Node::Entity("amp".into()))
            .with(Node::Entity("quot".into()))
            .with(Node::Character(0x219))
            .with(Node::Section("x<&]]>".into()))
            .with(Node::Instruction("target".into(), "a < b".into())),
    )];
    assert_eq!(data_xml(nodes, &[]).unwrap(), "<D a='&apos;\"&#65;&lt;'>&amp;\"&#537;<![CDATA[x<&]]]]><![CDATA[>]]> <?target a < b?></D>");
    for wrong in [Node::Entity("nbsp".into()), Node::Instruction("xml".into(), "version='1.0'".into()), Node::Instruction("t".into(), "a?><b/>".into()), Node::Instruction("a b".into(), "x".into())] {
        assert_eq!(code(data_xml(vec![Node::Element(element("D").with(wrong.clone()))], &[])), 3, "{wrong:?}");
    }
}

#[test]
fn the_number_of_a_record_is_the_one_in_its_xml() {
    // a log exported with a query counts its records again
    let mut chunk = Chunk::new(1);
    chunk.record(1, 1, &event(vec![]), &system(612));
    // a forwarded event states its number as text, outside of any template
    let forwarded = |number: &str| element("Event").child(element("System").child(element("EventRecordID").text(number)));
    chunk.record_with(2, |c| {
        c.put(&[0x0F, 1, 1, 0]);
        c.element(&forwarded("1447406953"), false);
    });
    // without a number, or with something else in its place, the number of the record header stands
    for (id, body) in [(3, forwarded("12a")), (4, forwarded("99999999999999999999")), (5, element("Event").child(element("EventRecordID").text("9"))), (6, element("Event").child(element("System").child(element("EventRecordID"))))] {
        chunk.record_with(id, |c| {
            c.put(&[0x0F, 1, 1, 0]);
            c.element(&body, false);
        });
    }
    let mut wrong = system(9);
    wrong[2] = string("9");
    chunk.record(7, 1, &event(vec![]), &wrong);
    assert_eq!(read_chunk(&chunk.finish()).ids(), [612, 1447406953, 3, 4, 5, 6, 7]);
}
