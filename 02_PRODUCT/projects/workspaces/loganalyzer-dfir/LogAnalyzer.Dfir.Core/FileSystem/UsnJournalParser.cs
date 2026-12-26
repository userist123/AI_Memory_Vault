using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.FileSystem;

/// <summary>
/// NTFS change journal as exported by Windows itself: <c>fsutil usn readjournal C: csv</c>. One event per completed operation
/// (the "Close" record, which carries every reason accumulated for that open of the file). fsutil prints times without a zone,
/// in the local time of the station that ran it; they are converted with an explicit zone and the raw text is kept.
/// The journal ID is kept on every event: read as a FILETIME it is the moment the journal was created.
/// </summary>
public sealed class UsnJournalParser(TimeZoneInfo? zone = null) : EvidenceParserBase
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "UsnJournalParser", Version = "1.0", Artifact = "Jurnalul de modificări NTFS (USN), export fsutil sau citire directă de către aplicație",
        SourceTypes = ["usn_journal"], FileNames = [], Fingerprints = ["usn_fsutil"],
        MaxInputBytes = 256L * 1024 * 1024,   // CSV export read whole (path reconstruction needs every row); larger exports: filter by time first
        SupportedOs = "Oricare (text produs de fsutil usn readjournal … csv pe Windows 10/11)",
        FormatVersions = ["fsutil usn readjournal csv (înregistrări USN v2–v4)", "citirea directă a aplicației (același CSV + coloana Time stamp UTC)"],
        Limitations =
        [
            "La citirea directă a aplicației ora este cea UTC înregistrată de volum. Ora din fsutil este ora locală a stației care a rulat exportul; se convertește cu fusul orar al stației de analiză (corect dacă e aceeași stație sau același fus). Pe corpus, conversia a fost verificată față de orele de rulare din Prefetch (UTC).",
            "Se emite câte un eveniment pentru fiecare înregistrare „Close”; înregistrările intermediare ale aceleiași operații sunt incluse în motivele ei.",
            "Calea completă este reconstruită din înregistrările jurnalului (nume + ID părinte); când un părinte nu apare în jurnal, calea începe cu „…”.",
            "Jurnalul acoperă doar intervalul păstrat de Windows (implicit 32 MB); ce e mai vechi nu mai există în el.",
        ],
        Status = ParserMaturity.Validated,
        Validation = "UsnJournalTests: două exporturi reale (corpus) identice pe USN-urile comune; orele convertite comparate cu Prefetch; ID-ul jurnalului comparat cu data instalării (SOFTWARE)",
    };

    public sealed record JournalHeader(string JournalId, long FirstUsn, long NextUsn);

    /// <summary>The header block above the CSV (USN Journal ID, First USN, Next USN) and the line where the CSV header starts.</summary>
    public static (JournalHeader Header, int CsvStart) ReadHeader(IReadOnlyList<string> lines)
    {
        string id = ""; long first = -1, next = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i].TrimStart('﻿');
            if (l.StartsWith("Usn,", StringComparison.Ordinal)) return (new JournalHeader(id, first, next), i);
            int colon = l.IndexOf(':');
            if (colon < 0) continue;
            var key = l[..colon].Trim();
            var val = l[(colon + 1)..].Trim();
            if (key.Equals("USN Journal ID", StringComparison.OrdinalIgnoreCase)) id = val;
            else if (key.Equals("First USN", StringComparison.OrdinalIgnoreCase)) first = ParseNumber(val);
            else if (key.Equals("Next USN", StringComparison.OrdinalIgnoreCase)) next = ParseNumber(val);
        }
        throw new InvalidDataException("Exportul nu conține antetul CSV „Usn,File name,…”.");
    }

    private static long ParseNumber(string v)
    {
        try
        {
            return v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? long.Parse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                                                                           : long.Parse(v, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidDataException($"Antetul exportului USN conține „{v}”, care nu este un număr valid.", ex);
        }
    }

    /// <summary>The journal ID read as a FILETIME: when the journal was created. Null when it is not a plausible time.</summary>
    public static DateTimeOffset? JournalCreatedUtc(string journalId)
    {
        try
        {
            var ft = ParseNumber(journalId);
            var t = DateTime.FromFileTimeUtc(ft);
            return t.Year is >= 2000 and <= 2100 ? new DateTimeOffset(t) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>What happened to the file, for the person who reads or searches the timeline: „creat”, „conținut schimbat”, „redenumit”, „șters”. The journal's own words stay beside it, and in the field Reason, which the rules read.</summary>
    public static string InWords(string reason)
    {
        bool Has(params string[] words) => words.Any(w => reason.Contains(w, StringComparison.Ordinal));   // „Named data extend” is a stream beside the file, not its content
        var said = new List<string>();
        if (Has("File create")) said.Add("creat");
        if (Has("Data overwrite", "Data extend", "Data truncation")) said.Add("conținut schimbat");
        if (Has("Rename:")) said.Add("redenumit sau mutat");
        if (Has("File delete")) said.Add("șters");
        if (said.Count == 0 && Has("Security change")) said.Add("drepturi schimbate");
        if (said.Count == 0 && Has("change", "Named data")) said.Add("proprietăți schimbate");
        return said.Count == 0 ? "folosit" : string.Join(", ", said);
    }

    /// <summary>True for the name a file has in the Recycle Bin: „$R”, six letters or digits, and the type of the file.</summary>
    public static bool IsInBin(string name) => name.Length >= 8 && name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && name.AsSpan(2, 6).IndexOfAnyExcept(BinName) < 0 && (name.Length == 8 || name[8] == '.');

    private static readonly System.Buffers.SearchValues<char> BinName = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789");

    /// <summary>The same for a rename, whose two names say more than the reason: a file deleted from the desktop is renamed into the Recycle Bin.</summary>
    private static string InWords(string reason, string name, string old) =>
        !reason.Contains("Rename: new name", StringComparison.Ordinal) || reason.Contains("File delete", StringComparison.Ordinal) ? InWords(reason)
        : IsInBin(name) && !IsInBin(old) ? "șters (trimis în Coșul de reciclare)" : IsInBin(old) && !IsInBin(name) ? "scos din Coșul de reciclare" : InWords(reason);

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var lines = File.ReadAllLines(fullPath, Encoding.UTF8);   // a UTF-16 export is recognised by its BOM
        var (header, start) = ReadHeader(lines);
        var rows = CsvReader.ReadRows(new StringReader(string.Join("\n", lines.Skip(start)))).ToList();
        var h = rows[0].Select(x => x.Trim()).ToList();
        int I(string name) => h.IndexOf(name) is var i and >= 0 ? i : throw new InvalidDataException($"Exportul USN nu are coloana „{name}”.");
        int iUsn = I("Usn"), iName = I("File name"), iReasonCode = I("Reason #"), iReason = I("Reason"), iTime = I("Time stamp"),
            iAttr = I("File attributes"), iId = I("File ID"), iParent = I("Parent file ID");
        int iUtc = h.IndexOf("Time stamp UTC");   // the application's own direct read (UsnJournalNative): the exact time, preferred to fsutil's local time

        // Names and parents from every record, for path reconstruction (the last name seen for an ID wins).
        var names = new Dictionary<string, (string Name, string Parent)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows.Skip(1).Where(r => r.Length > iParent)) names[r[iId]] = (r[iName], r[iParent]);
        string PathOf(string id)
        {
            var parts = new List<string>();
            for (int depth = 0; depth < 64 && names.TryGetValue(id, out var n); depth++)
            {
                parts.Add(n.Name);
                if (n.Parent == id) break;
                id = n.Parent;
            }
            parts.Reverse();
            return (names.ContainsKey(id) ? "" : "…\\") + string.Join("\\", parts);
        }

        // the zone the export was made in: the one the evidence item states (case / remote manifest), else the one given to the parser, else this machine's
        var zone = _zone;
        if (!string.IsNullOrWhiteSpace(item.Timezone))
        {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(item.Timezone.Trim()); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }   // an unknown id is ignored, never guessed
        }

        var oldNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // the record with the name before a rename is not a closed operation
        const string NoClose = "fără marcajul de închidere (Close)", RenamedFrom = "cu numele vechi al unei redenumiri (scris în rândul cu numele nou)";
        foreach (var r in rows.Skip(1))
        {
            ct.ThrowIfCancellationRequested();
            if (r.Length <= iParent) { result.MalformedRecords++; continue; }
            bool waits = r[iReason].Contains("Rename: old name", StringComparison.Ordinal) && oldNames.TryAdd(r[iId], r[iName]);
            if (!r[iReason].Contains("Close", StringComparison.Ordinal)) { if (!waits) result.Aside(NoClose); continue; }   // an old name that waits is counted when its rename is closed, or at the end
            Timestamp time;
            string timeSource;
            if (iUtc >= 0 && r.Length > iUtc && DateTimeOffset.TryParseExact(r[iUtc], "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var exact))
            { time = Timestamp.FromUtc(exact.UtcDateTime, r[iUtc], "jurnalul USN citit direct de aplicație, ora UTC înregistrată de volum"); timeSource = "UTC direct (citit de aplicație)"; }
            else if (DateTime.TryParseExact(r[iTime], "dd-MMM-yy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            {
                var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);
                time = Timestamp.FromUtc(utc, r[iTime], $"fsutil, ora locală convertită cu {zone.Id}" + (zone.IsAmbiguousTime(local) ? " (oră ambiguă la schimbarea orei)" : ""));
                timeSource = $"local convertit cu {zone.Id}" + (zone.IsAmbiguousTime(local) ? " (oră ambiguă)" : "");
            }
            else { time = Timestamp.Unknown(r[iTime]); timeSource = "necunoscută"; }
            var path = PathOf(r[iId]);
            bool waited = oldNames.Remove(r[iId], out var before);
            var old = waited && before != r[iName] ? before! : "";
            if (waited && !waits) result.Aside(old.Length > 0 ? RenamedFrom : NoClose);
            var e = new TimelineEvent
            {
                Time = time, Source = "USN", EvidenceId = item.EvidenceId, Path = path, Process = "",
                Summary = $"USN: {(old.Length > 0 ? old + " → " : "")}{r[iName]} — {InWords(r[iReason], r[iName], old)} (în jurnal: {r[iReason]})", TimeSemantics = "change journal record (operation closed)",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High,
                Locator = $"USN={r[iUsn]}",
                Fields =
                {
                    ["Usn"] = r[iUsn], ["FileName"] = r[iName], ["Reason"] = r[iReason], ["ReasonCode"] = r[iReasonCode],
                    ["Attributes"] = r[iAttr], ["FileId"] = r[iId], ["ParentFileId"] = r[iParent], ["JournalId"] = header.JournalId, ["TimeSource"] = timeSource,
                    ["FirstUsn"] = header.FirstUsn.ToString(CultureInfo.InvariantCulture), ["NextUsn"] = header.NextUsn.ToString(CultureInfo.InvariantCulture),
                },
            };
            if (old.Length > 0) e.Fields["OldName"] = old;
            sink.Add(e);
            result.Records++;
        }
        for (int i = 0; i < oldNames.Count; i++) result.Aside(NoClose);   // the journal ends before these renames are closed
    }
}
