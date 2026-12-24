// Compares what the engine wrote about a log with what Windows gives for the same file, record by record. Compiled by MotorCheck.ps1, on Windows
// with the compiler of Windows PowerShell 5.1: C# 5, .NET Framework.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text;
using System.Xml;

public sealed class MotorRecord
{
    public ulong Id;
    public uint Chunk;
    public string Xml;
}

/// <summary>The stream of the engine, frame by frame; anything the contract does not allow is an exception.</summary>
public sealed class MotorOutput : IDisposable
{
    private readonly BinaryReader _reader;
    public readonly List<string> Problems = new List<string>();
    public readonly List<int> Codes = new List<int>();
    public bool Complete;
    public ulong Records;

    public MotorOutput(string path)
    {
        _reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20));
        if (Encoding.ASCII.GetString(_reader.ReadBytes(8)) != "LAMOTOR1") throw new InvalidDataException("the start of the stream is missing");
    }

    /// <summary>The next record, or null at the end; problems on the way are kept.</summary>
    public MotorRecord Next()
    {
        while (!Complete)
        {
            uint length = _reader.ReadUInt32();
            if (length < 1 || length > 16 * 1024 * 1024) throw new InvalidDataException("a frame of " + length + " bytes");
            byte[] f = _reader.ReadBytes((int)length);
            if (f.Length != length) throw new InvalidDataException("the stream ends inside a frame");
            if (f[0] == 1)
            {
                Records++;
                MotorRecord r = new MotorRecord();
                r.Id = BitConverter.ToUInt64(f, 1);
                r.Chunk = BitConverter.ToUInt32(f, 17);
                r.Xml = new UTF8Encoding(false, true).GetString(f, 25, f.Length - 25);
                return r;
            }
            if (f[0] == 2)
            {
                Codes.Add(f[25]);
                if (Problems.Count < 1000)
                    Problems.Add("chunk " + BitConverter.ToUInt32(f, 1) + ", offset " + BitConverter.ToUInt32(f, 5) + ", records " + BitConverter.ToUInt64(f, 9) + "-" + BitConverter.ToUInt64(f, 17)
                                 + ", code " + f[25] + ": " + Encoding.ASCII.GetString(f, 26, f.Length - 26));
            }
            else if (f[0] == 255)
            {
                if (BitConverter.ToUInt64(f, 17) != Records) throw new InvalidDataException("the end frame counts other records than were sent");
                if (_reader.Read() != -1) throw new InvalidDataException("something follows the end frame");
                Complete = true;
            }
            else throw new InvalidDataException("a frame of the kind " + f[0]);
        }
        return null;
    }

    public void Dispose() { _reader.Dispose(); }
}

public sealed class MotorDifference
{
    public string Kind, File, Windows, Engine;
    public ulong Record;
    public long Count;
}

public sealed class MotorResult
{
    /// <summary>Records Windows returned; those of them it cannot turn into XML; records the engine sent.</summary>
    public long Windows, NoXml, Engine;
    /// <summary>Pairs: the same text to the last character; the same XML written in another way; different.</summary>
    public long Identical, SameTree, Different;
    /// <summary>Records only one side has.</summary>
    public long Missing, Extra;
    public double WindowsSeconds;
    /// <summary>Why Windows does not read the file, or not to its end.</summary>
    public string WindowsError;
    public List<string> Problems = new List<string>();
    public List<int> Codes = new List<int>();
    public bool Good { get { return WindowsError == null && Different == 0 && Missing == 0 && Extra == 0 && Problems.Count == 0; } }
}

public static class MotorCheck
{
    /// <summary>Differences of values (a failure) and of writing only (not a failure), one entry for each kind.</summary>
    public static readonly SortedDictionary<string, MotorDifference> Differences = new SortedDictionary<string, MotorDifference>(StringComparer.Ordinal);
    public static readonly SortedDictionary<string, MotorDifference> Writing = new SortedDictionary<string, MotorDifference>(StringComparer.Ordinal);

    private const int LookAhead = 2000;

    /// <summary>The stream against what Windows gives for the same log, in the order in which Windows gives it.</summary>
    public static MotorResult Compare(string name, string log, string stream) { return CompareRecords(name, FromWindows(log), stream); }

    /// <summary>The records of a log as Windows returns them; no XML = Windows cannot write that record.</summary>
    private static IEnumerable<MotorRecord> FromWindows(string log)
    {
        using (EventLogReader reader = new EventLogReader(new EventLogQuery(log, PathType.FilePath)))
        {
            while (true)
            {
                EventRecord e = reader.ReadEvent();
                if (e == null) yield break;
                MotorRecord record = new MotorRecord();
                using (e)
                {
                    long? id = e.RecordId;
                    record.Id = id.HasValue ? (ulong)id.Value : 0;
                    try { record.Xml = e.ToXml(); }
                    catch (EventLogException) { }
                }
                yield return record;
            }
        }
    }

    /// <summary>How long Windows needs for the whole log, every record written as XML.</summary>
    public static double WindowsSeconds(string log)
    {
        Stopwatch watch = Stopwatch.StartNew();
        using (IEnumerator<MotorRecord> records = FromWindows(log).GetEnumerator()) while (records.MoveNext()) { }
        return watch.Elapsed.TotalSeconds;
    }

    /// <summary>The comparison itself. Test-Compare.ps1 gives it records of its own in the place of those of Windows.</summary>
    public static MotorResult CompareRecords(string name, IEnumerable<MotorRecord> windows, string stream)
    {
        MotorResult result = new MotorResult();
        List<MotorRecord> ahead = new List<MotorRecord>();
        using (MotorOutput engine = new MotorOutput(stream))
        using (IEnumerator<MotorRecord> records = windows.GetEnumerator())
        {
            Stopwatch watch = new Stopwatch();
            try
            {
                while (true)
                {
                    watch.Start();
                    bool more = records.MoveNext();
                    watch.Stop();
                    if (!more) break;
                    result.Windows++;
                    Pair(name, result, engine, ahead, records.Current.Id, records.Current.Xml);
                }
            }
            catch (Exception ex)
            {
                if (!(ex is EventLogException || ex is UnauthorizedAccessException)) throw;
                watch.Stop();
                result.WindowsError = ex.GetType().Name + ": " + ex.Message.Trim();
            }
            result.WindowsSeconds = watch.Elapsed.TotalSeconds;
            MotorRecord left;
            while ((left = Take(engine, ahead)) != null) if (result.WindowsError == null) Extra(name, result, left);
            result.Engine = (long)engine.Records;
            result.Problems = engine.Problems;
            result.Codes = engine.Codes;
        }
        return result;
    }

    private static MotorRecord Take(MotorOutput engine, List<MotorRecord> ahead)
    {
        if (ahead.Count == 0) return engine.Next();
        MotorRecord first = ahead[0];
        ahead.RemoveAt(0);
        return first;
    }

    private static void Extra(string name, MotorResult result, MotorRecord record)
    {
        result.Extra++;
        Note(Differences, "a record that Windows does not return", name, record.Id, "", record.Xml);
    }

    /// <summary>Finds the record of the engine that belongs to a record of Windows: the next one, unless the numbers in the XML say otherwise.</summary>
    private static void Pair(string name, MotorResult result, MotorOutput engine, List<MotorRecord> ahead, ulong id, string xml)
    {
        if (xml == null) result.NoXml++;
        string number = xml == null ? id.ToString() : Number(xml);
        int at = 0;
        while (true)
        {
            if (at == ahead.Count)
            {
                MotorRecord next = at < LookAhead ? engine.Next() : null;
                if (next == null)
                {
                    if (xml == null) return;
                    result.Missing++;
                    Note(Differences, "a record that the engine does not send", name, id, xml, "");
                    return;
                }
                ahead.Add(next);
            }
            if (ahead[at].Xml == xml || Number(ahead[at].Xml) == number) break;
            at++;
        }
        for (int i = 0; i < at; i++) Extra(name, result, ahead[i]);
        MotorRecord mine = ahead[at];
        ahead.RemoveRange(0, at + 1);
        if (xml == null) return;
        if (mine.Id != id) Note(Differences, "the number of the frame is not EventRecord.RecordId", name, id, id.ToString(), mine.Id.ToString());
        if (mine.Xml == xml)
        {
            if (mine.Id == id) result.Identical++; else result.Different++;
            return;
        }
        List<MotorDifference> found = Trees(xml, mine.Xml);
        foreach (MotorDifference d in found) Note(Differences, d.Kind, name, id, d.Windows, d.Engine);
        if (found.Count == 0 && mine.Id == id)
        {
            result.SameTree++;
            int from = 0;
            while (from < xml.Length && from < mine.Xml.Length && xml[from] == mine.Xml[from]) from++;
            int start = Math.Max(0, from - 30);
            string w = xml.Substring(start), m = mine.Xml.Substring(start);
            Note(Writing, Shape(xml.Substring(from)) + " / " + Shape(mine.Xml.Substring(from)), name, id, w, m);
        }
        else result.Different++;
    }

    private static string Number(string xml)
    {
        int start = xml.IndexOf("<EventRecordID>", StringComparison.Ordinal);
        int end = start < 0 ? -1 : xml.IndexOf('<', start + 15);
        return end < 0 ? null : xml.Substring(start + 15, end - start - 15);
    }

    private static void Note(SortedDictionary<string, MotorDifference> notes, string kind, string file, ulong record, string windows, string engine)
    {
        MotorDifference note;
        if (!notes.TryGetValue(kind, out note))
        {
            note = new MotorDifference();
            note.Kind = kind; note.File = file; note.Record = record; note.Windows = Short(windows); note.Engine = Short(engine);
            notes.Add(kind, note);
        }
        note.Count++;
    }

    /// <summary>At most 220 characters, everything outside printable ASCII as a number.</summary>
    private static string Short(string text)
    {
        StringBuilder b = new StringBuilder();
        foreach (char c in text)
        {
            if (b.Length > 220) { b.Append(" ... (").Append(text.Length).Append(" characters)"); break; }
            if (c >= ' ' && c < 127) b.Append(c); else b.Append("\\u").Append(((int)c).ToString("x4"));
        }
        return b.ToString();
    }

    /// <summary>What a text looks like, so that two different faults at the same place are two kinds: `0x1f` is `9a9a`, `a text` is `a a`.</summary>
    private static string Shape(string text)
    {
        StringBuilder b = new StringBuilder();
        foreach (char c in text)
        {
            char s = c >= '0' && c <= '9' ? '9' : c >= 'a' && c <= 'z' ? 'a' : c >= 'A' && c <= 'Z' ? 'A' : c > ' ' && c < 127 ? c : c == ' ' ? ' ' : '?';
            if (b.Length > 0 && b[b.Length - 1] == s) continue;
            b.Append(s);
            if (b.Length == 14) break;
        }
        return b.ToString();
    }

    private static List<MotorDifference> Trees(string windows, string engine)
    {
        List<MotorDifference> found = new List<MotorDifference>();
        XmlDocument w, e;
        try { e = Parse(engine, true); }
        catch (XmlException ex) { Add(found, "the XML of the engine cannot be read", windows, ex.Message + " " + engine); return found; }
        try { w = Parse(windows, false); }
        catch (XmlException ex) { Add(found, "the XML of Windows cannot be read and is not the same", ex.Message + " " + windows, engine); return found; }
        Elements("", w.DocumentElement, e.DocumentElement, found);
        return found;
    }

    private static XmlDocument Parse(string text, bool strict)
    {
        XmlReaderSettings settings = new XmlReaderSettings();
        settings.CheckCharacters = strict;
        settings.DtdProcessing = DtdProcessing.Prohibit;
        settings.XmlResolver = null;
        XmlDocument document = new XmlDocument();
        document.PreserveWhitespace = true;
        document.XmlResolver = null;
        using (XmlReader reader = XmlReader.Create(new StringReader(text), settings)) document.Load(reader);
        return document;
    }

    private static void Add(List<MotorDifference> found, string kind, string windows, string engine)
    {
        if (found.Count >= 20) return;
        MotorDifference d = new MotorDifference();
        d.Kind = kind; d.Windows = windows; d.Engine = engine;
        found.Add(d);
    }

    private static void Elements(string path, XmlElement w, XmlElement e, List<MotorDifference> found)
    {
        if (w.Name != e.Name || w.NamespaceURI != e.NamespaceURI) { Add(found, path + "/" + w.Name + ": another element", w.OuterXml, e.OuterXml); return; }
        path = path + "/" + w.Name;
        string order1 = "", order2 = "";
        foreach (XmlAttribute a in w.Attributes)
        {
            order1 += a.Name + " ";
            XmlAttribute b = e.Attributes[a.Name];
            if (b == null) Add(found, path + "/@" + a.Name + ": only Windows has it", w.OuterXml, e.OuterXml);
            else if (a.Value != b.Value) Add(found, path + "/@" + a.Name + ": " + Shape(a.Value) + " / " + Shape(b.Value), a.Value, b.Value);
        }
        foreach (XmlAttribute b in e.Attributes)
        {
            order2 += b.Name + " ";
            if (w.Attributes[b.Name] == null) Add(found, path + "/@" + b.Name + ": only the engine has it", w.OuterXml, e.OuterXml);
        }
        if (order1 != order2) Add(found, path + ": other attributes, or in another order", order1, order2);
        string text1 = Text(w), text2 = Text(e);
        if (text1 != text2) Add(found, path + ": " + Shape(text1) + " / " + Shape(text2), text1, text2);
        List<XmlElement> inner1 = Inner(w), inner2 = Inner(e);
        if (inner1.Count != inner2.Count) Add(found, path + ": " + "another number of elements inside", inner1.Count + ": " + w.InnerXml, inner2.Count + ": " + e.InnerXml);
        for (int i = 0; i < inner1.Count && i < inner2.Count; i++) Elements(path, inner1[i], inner2[i], found);
    }

    private static string Text(XmlElement element)
    {
        StringBuilder b = new StringBuilder();
        foreach (XmlNode node in element.ChildNodes) if (!(node is XmlElement)) b.Append(node.Value);
        return b.ToString();
    }

    private static List<XmlElement> Inner(XmlElement element)
    {
        List<XmlElement> list = new List<XmlElement>();
        foreach (XmlNode node in element.ChildNodes) { XmlElement e = node as XmlElement; if (e != null) list.Add(e); }
        return list;
    }

    /// <summary>The records of a stream: `number@chunk`.</summary>
    public static string[] Records(string stream)
    {
        List<string> list = new List<string>();
        using (MotorOutput engine = new MotorOutput(stream))
        {
            MotorRecord r;
            while ((r = engine.Next()) != null) list.Add(r.Id + "@" + r.Chunk);
        }
        return list.ToArray();
    }

    // ---- copies made for the check ----

    private const int Header = 4096, Chunk = 65536;

    public static int Chunks(string log) { return (int)((new FileInfo(log).Length - Header) / Chunk); }

    /// <summary>The chunk with the oldest records, by the numbers in the headers of the chunks; 0 = the log did not go on over its beginning: no
    /// chunk before that one holds records.</summary>
    public static int Oldest(string log)
    {
        int first = -1, oldest = 0, count = Chunks(log);
        ulong lowest = ulong.MaxValue;
        byte[] head = new byte[16];
        using (FileStream f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (int i = 0; i < count; i++)
            {
                f.Position = Header + (long)i * Chunk;
                if (f.Read(head, 0, head.Length) != head.Length || Encoding.ASCII.GetString(head, 0, 7) != "ElfChnk") continue;
                ulong number = BitConverter.ToUInt64(head, 8);
                // a chunk without records
                if (number == 0 || number == ulong.MaxValue) continue;
                if (first < 0) first = i;
                if (number < lowest) { lowest = number; oldest = i; }
            }
        }
        return oldest == first ? 0 : oldest;
    }

    /// <summary>A copy of a stream with one fault in the middle of it: `caracter` = another character in one record, `lipsa` = one record less,
    /// `schimb` = two records in the other order. It stays a valid stream. A comparison that does not find the fault proves nothing.</summary>
    public static void Plant(string stream, string target, string fault)
    {
        byte[] d = File.ReadAllBytes(stream);
        List<byte[]> frames = new List<byte[]>();
        List<int> records = new List<int>();
        for (int at = 8; at < d.Length; at += frames[frames.Count - 1].Length)
        {
            byte[] frame = new byte[4 + BitConverter.ToInt32(d, at)];
            Buffer.BlockCopy(d, at, frame, 0, frame.Length);
            if (frame[4] == 1) records.Add(frames.Count);
            frames.Add(frame);
        }
        if (records.Count < 3) throw new ArgumentException("a stream with fewer than three records");
        int one = records[records.Count / 2], next = records[records.Count / 2 + 1];
        byte[] first = frames[one];
        if (fault == "caracter")
        {
            // the last digit of the event ID: every event has one
            int at = Encoding.GetEncoding(28591).GetString(first).IndexOf("</EventID>", StringComparison.Ordinal) - 1;
            if (at < 0 || first[at] < '0' || first[at] > '9') throw new ArgumentException("a record without an event ID");
            first[at] = (byte)(first[at] == '9' ? '0' : first[at] + 1);
        }
        else if (fault == "lipsa")
        {
            frames.RemoveAt(one);
            BitConverter.GetBytes((ulong)records.Count - 1).CopyTo(frames[frames.Count - 1], 21);
        }
        else if (fault == "schimb")
        {
            frames[one] = frames[next];
            frames[next] = first;
        }
        else throw new ArgumentException("an unknown fault: " + fault);
        using (FileStream f = new FileStream(target, FileMode.Create, FileAccess.Write))
        {
            f.Write(d, 0, 8);
            foreach (byte[] frame in frames) f.Write(frame, 0, frame.Length);
        }
    }

    /// <summary>The first `length` bytes of a log.</summary>
    public static void Cut(string log, string target, long length)
    {
        File.Copy(log, target, true);
        using (FileStream f = new FileStream(target, FileMode.Open, FileAccess.Write)) f.SetLength(length);
    }

    /// <summary>A copy of a log that the Event Log service holds open.</summary>
    public static void CopyOpen(string log, string target)
    {
        using (FileStream from = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (FileStream to = new FileStream(target, FileMode.Create, FileAccess.Write)) from.CopyTo(to, 1 << 20);
    }
}
