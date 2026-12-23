using System.Globalization;
using System.Text.Json;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Acquisition;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>The snapshot of <see cref="PhoneLinkCollector"/>: one row for each profile that has files of a linked phone; a profile that could not be read is a gap, not „no phone”.</summary>
public sealed class PhoneLinkParser : EvidenceParserBase
{
    public const string EventSource = "Legătura cu telefonul";
    private const int MaxNameChars = 200;

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "PhoneLinkParser", Version = "1.0", Artifact = "Telefoanele legate prin „Legătura cu telefonul” (instantaneu JSON la colectare)",
        SourceTypes = [PhoneLinkCollector.SourceType], FileNames = [], Fingerprints = ["json"], MaxInputBytes = 4_000_000,
        SupportedOs = "Windows 10 și 11 (aplicația Microsoft.YourPhone)",
        FormatVersions = [PhoneLinkCollector.Schema],
        Limitations =
        [
            "Arată numai că un telefon este sau a fost legat în acel profil, câte telefoane au un folder al lor și datele fișierelor.",
            "Mesajele, contactele, apelurile și pozele nu au fost deschise, copiate sau numărate.",
            "După dezlegarea telefonului sau ștergerea aplicației, fișierele pot lipsi.",
        ],
        Status = ParserMaturity.Tested,
        Validation = "PhoneLinkTests: profiluri sintetice (legat, nelegat, două telefoane, de necitit) și JSON ostil",
    };

    /// <summary>A JSON object whose "schema" is the one of the collector.</summary>
    public static bool LooksLikePhoneLinkJson(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 4_000_000 }) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            return Text(doc.RootElement, "schema") == PhoneLinkCollector.Schema;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(fs);
        var root = doc.RootElement;
        if (Text(root, "schema") != PhoneLinkCollector.Schema || !root.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Fișierul nu are lista profilurilor cu telefoane legate.");
        var machine = DefenderDetectionHistoryParser.Safe(Text(root, "machine"));
        int at = -1;
        foreach (var p in profiles.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (++at > PhoneLinkCollector.MaxProfiles) { result.MalformedRecords++; break; }   // the collector writes no more
            string Clean(string name) => Text(p, name) is var s && s.Length > MaxNameChars ? DefenderDetectionHistoryParser.Safe(s[..MaxNameChars]) + "…" : DefenderDetectionHistoryParser.Safe(Text(p, name));
            string account = Clean("account"), unread = Clean("unread");
            if (unread.Length > 0)
            {
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, account.Length == 0 ? unread : $"profilul „{account}” nu a putut fi citit ({unread})",
                    "Nu se știe dacă acolo a fost legat un telefon", "Rulare ca administrator", "Posibil"));
                continue;
            }
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("phones", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var phones) || phones < 0) { result.MalformedRecords++; continue; }
            if (phones == 0) continue;
            DateTimeOffset? When(string name) => DateTimeOffset.TryParse(Text(p, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) && t.Year >= 2016 && t <= DateTimeOffset.UtcNow.AddDays(1) ? t : null;
            var (first, last) = (When("firstUtc"), When("lastUtc"));
            var dates = first is null || last is null ? "fără date care să poată fi citite" : $"cea mai veche dată a lor: {CaseClock.At(first)}; ultima scriere: {CaseClock.At(last)}";
            sink.Add(new TimelineEvent
            {
                Time = last is { } l ? Timestamp.FromUtc(l.UtcDateTime, Text(p, "lastUtc"), "data fișierului (UTC)") : Timestamp.Unknown(), TimeSemantics = "ultima scriere a fișierelor telefonului legat",
                Source = EventSource, EvidenceId = item.EvidenceId, Host = machine, TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium, Locator = $"profiles[{at}]",
                Summary = $"În profilul „{account}” sunt fișierele {(phones == 1 ? "unui telefon legat" : "a " + RoText.Count(phones, "telefon legat", "telefoane legate"))} prin aplicația Windows „Legătura cu telefonul” ({dates}). "
                        + "Arată că un telefon este sau a fost legat aici; mesajele, contactele și pozele nu au fost deschise.",
                Fields = new(StringComparer.OrdinalIgnoreCase) { ["Account"] = account, ["Sid"] = Clean("sid"), ["Phones"] = phones.ToString(CultureInfo.InvariantCulture), ["FirstUtc"] = first?.ToString("o", CultureInfo.InvariantCulture) ?? "" },
            });
            result.Records++;
        }
    }
}
