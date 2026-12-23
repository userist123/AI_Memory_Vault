using System.Buffers.Binary;
using System.Globalization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The installations of Windows that the registry remembers, one timeline row each: the present one (SOFTWARE, <see cref="CurrentKey"/>: <c>InstallDate</c>, <c>InstallTime</c>,
/// <c>ProductName</c>, <c>DisplayVersion</c>, <c>CurrentBuild</c>) and those before a big update (SYSTEM, <c>Setup\Source OS (Updated on …)</c>, the same values). A big update writes
/// <c>InstallDate</c> again, so it is the date of the last one, not of the first installation. The date in the name of a Source OS key is local, its order of day and month depends on
/// the station and it is the start of the update, and the write times of these keys are rewritten together: the name is kept as text and neither is used as a time.
/// Whoever can write the registry can write these values: they are cleaned, their number is limited, and a date that cannot be real is never placed on the timeline.
/// </summary>
public static class WindowsHistoryReader
{
    public const string EventSource = "Instalare Windows";
    public const string CurrentKey = @"Microsoft\Windows NT\CurrentVersion";
    /// <summary>Most earlier installations read from one hive; the rest are reported as a gap.</summary>
    public const int MaxEarlier = 50;
    /// <summary>What the time of a row is; kept in the case, so that a reopened case still tells a date that its own second value does not confirm.</summary>
    internal const string Meaning = "data instalării notată de Windows în registru (InstallDate); o actualizare mare o scrie din nou",
        Disputed = "data instalării notată în registru (InstallDate), care nu se potrivește cu ora scrisă alături (InstallTime)";
    internal const string CurrentHive = "SOFTWARE", EarlierHive = "SYSTEM";
    private const string SetupKey = "Setup", EarlierPrefix = "Source OS";
    private const int MaxValueChars = 64, MaxKeyNameChars = 100, FirstWindows11Build = 22000;
    /// <summary>Windows 7, the oldest one with these evidence sources, is of 2009.</summary>
    private static readonly DateTimeOffset Oldest = new(2009, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The present installation, from a SOFTWARE hive.</summary>
    public static void ReadCurrent(RawRegistry reg, EvidenceItem item, IEventSink sink, ParseResult result)
    {
        if (reg.OpenKey(CurrentKey) is not { } key || !Any(key)) return;
        if (Emit(CurrentHive, key, CurrentKey, "", item, sink, result) is { Length: > 0 } why)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"data instalării Windows din registru nu poate fi folosită: {why}",
                "Nu se știe de când este pe stație acest Windows, deci nici ce urme mai vechi a putut reface o actualizare", "Folderul Windows\\Panther și jurnalele de la instalare", "Parțial"));
    }

    /// <summary>The installations before the big updates, from a SYSTEM hive.</summary>
    public static void ReadEarlier(RawRegistry reg, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        if (reg.OpenKey(SetupKey) is not { } setup) return;
        int read = 0, damaged = 0, badDates = 0;
        foreach (var offset in reg.ChildOffsets(setup))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!reg.ChildName(offset).StartsWith(EarlierPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (++read > MaxEarlier)
                {
                    result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxEarlier)} de instalări anterioare în registru; restul nu au fost citite",
                        "Instalările de după limită lipsesc din cronologie", "Citirea cheii Setup din registrul copiat, cu altă unealtă", "Posibil"));
                    break;
                }
                var key = reg.ReadChild(setup, offset);
                var name = RemoteToolLogText.Sane(key.Path[(setup.Path.Length + 1)..], MaxKeyNameChars);
                if (Emit(EarlierHive, key, $@"{SetupKey}\{name}", name, item, sink, result).Length > 0) badDates++;
            }
            catch (InvalidDataException) { damaged++; }   // the installations already read stay
        }
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(damaged, "cheie", "chei")} din Setup nu {(damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte)",
                "Pot lipsi instalări anterioare ale Windows", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (badDates > 0)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.CountFem(badDates, "instalare anterioară", "instalări anterioare")} a Windows {(badDates == 1 ? "are" : "au")} în registru o dată care nu poate fi folosită (lipsește, este de alt tip, dinaintea anului 2009 sau din viitor)",
                "Instalarea este în listă, fără loc pe cronologie", "", "Nu"));
    }

    private static bool Any(RawKey key) => new[] { "ProductName", "CurrentBuild", "InstallDate" }.Any(v => key.Value(v) is not null);

    /// <summary>Adds the row; returns why its date cannot be used, "" when it can.</summary>
    private static string Emit(string hive, RawKey key, string path, string keyName, EvidenceItem item, IEventSink sink, ParseResult result)
    {
        string Text(string value) => key.Value(value) is { Type: RawValue.RegSz } v ? RemoteToolLogText.Sane(v.AsText, MaxValueChars).Trim() : "";
        string product = Text("ProductName"), release = Text("DisplayVersion") is { Length: > 0 } d ? d : Text("ReleaseId"), build = Text("CurrentBuild");
        var (at, written, why) = DateOf(key);
        bool agrees = at is not { } t || TimeAgrees(key, t);
        var name = Name(product, release, build);
        var since = at is { } known ? $"din {CaseClock.At(known)}" : $"fără o dată de instalare care să poată fi folosită ({why})";
        var doubt = agrees ? "" : " Ora scrisă alături (InstallTime) spune altceva, deci cel puțin una dintre valori nu este cea scrisă de Windows.";
        sink.Add(new TimelineEvent
        {
            Time = at is { } utc ? Timestamp.FromUtc(utc.UtcDateTime, written, "secunde Unix din registru (UTC)") : Timestamp.Unknown(written), TimeSemantics = agrees ? Meaning : Disputed,
            Source = EventSource, EvidenceId = item.EvidenceId, Provider = name,
            Summary = (hive == CurrentHive
                ? $"Registrul arată {name}, pe stație {since}. Data este a ultimei instalări sau actualizări mari, nu neapărat a primei instalări."
                : $"Înaintea unei actualizări mari, pe stație a fost {name}, {since}. Cheia din registru: „{keyName}”; data din numele ei este locală și este doar un text.") + doubt,
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = agrees ? Confidence.Medium : Confidence.Low,
            Locator = $@"{hive}\{path}\InstallDate",
            Fields = { ["ProductName"] = product, ["DisplayVersion"] = release, ["CurrentBuild"] = build, ["InstallDate"] = written, ["Key"] = $@"{hive}\{path}" },
        });
        result.Records++;
        return at is null ? why : "";
    }

    /// <summary>„Windows 11 Pro 25H2 (26200)”. Windows 11 still writes „Windows 10” as its product name: from its first build on, the number decides.</summary>
    internal static string Name(string product, string release, string build)
    {
        if (int.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= FirstWindows11Build && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            product = "Windows 11" + product[10..];
        return string.Join(" ", new[] { product.Length > 0 ? product : "Windows (fără nume în registru)", release, build.Length > 0 ? $"({build})" : "" }.Where(p => p.Length > 0));
    }

    private static (DateTimeOffset? At, string Written, string Why) DateOf(RawKey key)
    {
        if (key.Value("InstallDate") is not { } v) return (null, "", "valoarea InstallDate lipsește");
        if (v.Type != RawValue.RegDword || v.Data.Length != 4) return (null, "", "valoarea InstallDate este de alt tip decât o scrie Windows");
        uint seconds = BinaryPrimitives.ReadUInt32LittleEndian(v.Data);
        var written = seconds.ToString(CultureInfo.InvariantCulture);
        if (seconds == 0) return (null, written, "valoarea InstallDate este 0");
        var at = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return at < Oldest ? (null, written, "valoarea InstallDate este dinaintea anului 2009")
            : at > DateTimeOffset.UtcNow + RemoteToolLogText.FutureTolerance ? (null, written, "valoarea InstallDate este din viitor")
            : (at, written, "");
    }

    /// <summary>Windows writes the same moment twice, in seconds and as a FILETIME. Without the second value nothing is contradicted (older Windows did not write it).</summary>
    private static bool TimeAgrees(RawKey key, DateTimeOffset at) =>
        key.Value("InstallTime") is not { } v
        || v.Type == RawValue.RegQword && v.Data.Length == 8 && Timestamp.FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(v.Data), "InstallTime").Utc is { } second && (second - at).Duration() <= TimeSpan.FromHours(1);
}
