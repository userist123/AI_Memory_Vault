using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Motor;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// One record of a log, with the values an event of the case is made from. The Windows reader gives them through its own functions, the engine through the
/// XML of the event, which Windows renders from the same values: <see cref="EvtxParser"/> makes the event in one place, from either.
/// </summary>
internal interface IEvtxRecord : IDisposable
{
    int Id { get; }
    string? ProviderName { get; }
    string? LogName { get; }
    string? MachineName { get; }
    string? UserId { get; }
    int? ProcessId { get; }
    long? RecordId { get; }
    /// <summary>As the Windows reader gives it: local time.</summary>
    DateTime? TimeCreated { get; }
    EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields);
    string? FormatDescription();
}

internal interface IEvtxReader : IDisposable
{
    /// <summary>The next record; null = the end. An <see cref="EventLogException"/> = this record cannot be read, the reading can go on.</summary>
    IEvtxRecord? Read();
}

/// <summary>The reader of Windows (EventLog API over a file).</summary>
internal sealed class WindowsEvtxReader(EventLogReader reader) : IEvtxReader
{
    public static WindowsEvtxReader Open(string path) => new(new EventLogReader(path, PathType.FilePath));

    /// <summary>
    /// Only the records of some providers. The filter only saves time: the caller looks at the provider of what it gets, so a Windows that refuses the
    /// filter is read without it.
    /// </summary>
    public static WindowsEvtxReader Open(string path, IEnumerable<string> providers)
    {
        var filter = $"*[System[Provider[{string.Join(" or ", providers.Select(p => $"@Name='{p}'"))}]]]";
        try { return new(new EventLogReader(new EventLogQuery(path, PathType.FilePath, filter))); }
        catch (EventLogException) { return Open(path); }
    }

    public IEvtxRecord? Read() => reader.ReadEvent() is { } record ? new Record(record) : null;
    public void Dispose() => reader.Dispose();

    private sealed class Record(EventRecord record) : IEvtxRecord
    {
        public int Id => record.Id;
        public string? ProviderName => record.ProviderName;
        public string? LogName => record.LogName;
        public string? MachineName => record.MachineName;
        public string? UserId => record.UserId?.Value;
        public int? ProcessId => record.ProcessId;
        public long? RecordId => record.RecordId;
        public DateTime? TimeCreated => record.TimeCreated;
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(record.ToXml, fields);
        public string? FormatDescription() => record.FormatDescription();
        public void Dispose() => record.Dispose();
    }
}

/// <summary>
/// A record as the engine gives it. The values are read from the XML exactly as <see cref="EventLogRecord"/> reads them from the event: a value that is
/// missing is null, the numbers have the same range, the time is the same FILETIME turned into local time by the same function. A value that does not fit
/// throws (<see cref="FormatException"/>, <see cref="OverflowException"/>): nothing is guessed, the Windows reader is asked for that record.
/// </summary>
internal sealed class XmlEvtxRecord : IEvtxRecord
{
    private readonly XDocument _event;
    private readonly bool _cleaned;
    private readonly Func<IEvtxRecord, string?> _description;

    /// <param name="description">Asked for the text Windows has for the event, only when it is needed.</param>
    public XmlEvtxRecord(string xml, Func<IEvtxRecord, string?> description)
    {
        _description = description;
        var clean = EvtxParser.WithoutForbiddenCharacters(xml);
        _cleaned = !ReferenceEquals(clean, xml);
        _event = SafeXml.Parse(clean);
        var ns = _event.Root!.Name.Namespace;
        var system = _event.Root.Name.LocalName == "Event" ? _event.Root.Element(ns + "System") : null;
        if (system is null) throw new InvalidDataException("textul nu este al unui eveniment Windows");
        string? Element(string name) => system.Element(ns + name) is { Value.Length: > 0 } e ? e.Value : null;
        string? Attribute(string element, string name) => (string?)system.Element(ns + element)?.Attribute(name);

        Id = Element("EventID") is { } id ? ushort.Parse(id, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
        ProviderName = Attribute("Provider", "Name");
        LogName = Element("Channel");
        MachineName = Element("Computer");
        UserId = Attribute("Security", "UserID");
        ProcessId = Attribute("Execution", "ProcessID") is { } pid ? unchecked((int)uint.Parse(pid, NumberStyles.None, CultureInfo.InvariantCulture)) : null;
        RecordId = Element("EventRecordID") is { } record ? unchecked((long)ulong.Parse(record, NumberStyles.None, CultureInfo.InvariantCulture)) : null;
        TimeCreated = Attribute("TimeCreated", "SystemTime") is { } time ? Local(time) : null;
    }

    /// <summary>„2023-01-01T10:00:00.1234567Z”, the FILETIME of the event with all its digits, given as <see cref="EventLogRecord.TimeCreated"/> gives it.</summary>
    private static DateTime Local(string systemTime) =>
        DateTime.FromFileTime(DateTime.ParseExact(systemTime, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).ToFileTimeUtc());

    public int Id { get; }
    public string? ProviderName { get; }
    public string? LogName { get; }
    public string? MachineName { get; }
    public string? UserId { get; }
    public int? ProcessId { get; }
    public long? RecordId { get; }
    public DateTime? TimeCreated { get; }

    public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields)
    {
        EvtxParser.ExtractFields(_event, fields);
        return _cleaned ? EvtxParser.XmlOutcome.Cleaned : EvtxParser.XmlOutcome.Clean;
    }

    public string? FormatDescription() => _description(this);
    public void Dispose() { }
}

/// <summary>
/// The texts Windows has for the events of some providers: a second reading of the same file, by the Windows reader, opened at the first event that needs a
/// text and walked in step with the engine, so nothing is kept in memory. The next record of these providers must be the one the engine gave; when it is
/// not, no text is given for either: a <see cref="MotorException"/> ends the use of the engine for this log.
/// </summary>
internal sealed class EvtxDescriptions(Func<IEvtxReader> open, Func<string, bool> isNeeded) : IDisposable
{
    private IEvtxReader? _reader;

    /// <summary>Exceptions of <see cref="IEvtxRecord.FormatDescription"/> itself pass unchanged: they mean what they mean for the Windows reader.</summary>
    public string? Of(IEvtxRecord wanted)
    {
        using var record = Next();
        if (record.RecordId != wanted.RecordId || record.Id != wanted.Id || record.TimeCreated?.ToUniversalTime() != wanted.TimeCreated?.ToUniversalTime())
            throw new MotorException($"la înregistrarea {wanted.RecordId}, cititorul Windows a dat o altă înregistrare ({record.RecordId})");
        return record.FormatDescription();
    }

    private IEvtxRecord Next()
    {
        try
        {
            _reader ??= open();
            while (_reader.Read() is { } record)
            {
                if (isNeeded(record.ProviderName ?? "")) return record;
                record.Dispose();
            }
        }
        catch (Exception ex) when (EvtxParser.IsRecordError(ex) || ex is UnauthorizedAccessException or IOException)
        {
            throw new MotorException("cititorul Windows nu a putut da textul unui eveniment", ex);
        }
        throw new MotorException("cititorul Windows nu mai are înregistrarea al cărei text a fost cerut");
    }

    public void Dispose() => _reader?.Dispose();
}
