using System.Buffers.Binary;
using System.Globalization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The screens Windows keeps in the SYSTEM hive: <c>Enum\DISPLAY\&lt;monitor id&gt;\&lt;instance&gt;</c>, with the EDID in <c>Device Parameters</c> (<see cref="ScreenIdentity"/>) and the times of the
/// device properties: 0064 last installation (it changes with the driver), 0065 first installation, 0066 last arrival, 0067 last removal (DEVPKEY_Device_InstallDate … LastRemovalDate, Windows 8 and later).
/// One row per instance: the same screen on another connector has a row of its own. A row says which screen was attached, never what was shown on it nor who attached it.
/// The names, the numbers and the count can be written by whoever can write the hive or build a screen: all are limited and cleaned, a time that cannot be real is said and never placed in time.
/// </summary>
public sealed class ScreensParser : EvidenceParserBase
{
    public const string EventSource = "Ecrane";
    /// <summary>Most screens read from one hive; the rest are reported as a gap.</summary>
    public const int MaxScreens = 1_000;
    /// <summary>These properties exist since Windows 7 (2009); an earlier year is a wrong clock or a written value.</summary>
    public const int MinYear = 2009;
    public const string ArrivalTime = "screen last arrival (DEVPKEY 0066)", FirstInstallTime = "screen first install (DEVPKEY 0065)", InstallTime = "screen last install (DEVPKEY 0064)",
                        KeyTime = "device instance key last written";
    /// <summary>The name Windows gives a screen that does not say what it is.</summary>
    public const string NoName = "Default_Monitor";
    private const string PropertySet = "{83da6326-97a6-4088-9453-a1923f573b29}";
    private const int MaxChildren = 256, MaxNameChars = 128;

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "ScreensParser", Version = "1.0", Artifact = "Hive SYSTEM — ecranele legate la stație (Enum\\DISPLAY, EDID)",
        SourceTypes = ["system_hive"], FileNames = ["SYSTEM", "SYSTEM.hiv", "HKLM_SYSTEM.hiv"], Fingerprints = ["regf"],
        SupportedOs = "Oricare (citire offline cu RawRegistry)",
        FormatVersions = ["Enum\\DISPLAY + EDID (primii 128 de octeți) + Properties\\{83da6326-…}\\0064…0067 (Windows 8 – 11)"],
        Limitations =
        [
            "Doar ultima conectare și ultima deconectare a fiecărui ecran; conectările dintre ele nu sunt păstrate în registru.",
            "Producătorul, numele, seria și anul sunt cele pe care ecranul le spune despre el; extensiile EDID nu sunt citite.",
            "Același ecran legat la altă ieșire video are un rând separat.",
            "Nu arată ce s-a văzut pe ecran și nici cine l-a legat.",
            $"Se citesc cel mult {RoText.Number(MaxScreens)} de ecrane; restul se spune ca lacună.",
        ],
        Status = ParserMaturity.Tested,
        Validation = "ScreensParserTests: EDID și hive sintetice (lungimi, sumă de control, texte și ore ostile, 10.000 de ecrane)",
    };

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var reg = new RawRegistry(fs);
        int current = reg.ReadValue("Select", "Current") is { Length: >= 4 } c ? BinaryPrimitives.ReadInt32LittleEndian(c) : 1;
        var controlSet = $"ControlSet{current:D3}";
        var root = $@"{controlSet}\Enum\DISPLAY";
        if (reg.OpenKey(root) is not { } display)
        {
            // Enum\ROOT is in every Windows: without it this is a part of a hive, about which nothing is claimed
            if (reg.OpenKey($@"{controlSet}\Enum\ROOT") is not null)
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.NotAvailable, $"cheia {root} lipsește, deși Windows o ține pe orice calculator (poate a fost ștearsă)",
                    "Nu se știe ce ecrane au fost legate la stație", "Alt exemplar al registrului SYSTEM (copie de umbră, copie de rezervă); jurnalul setupapi.dev.log", "Posibil, din alt exemplar"));
            return;
        }
        int read = 0, damaged = 0, unknownForm = 0, badTimes = 0;
        bool capped = false;
        foreach (var modelAt in reg.ChildOffsets(display))
        {
            if (capped) break;
            ct.ThrowIfCancellationRequested();
            if (Child(reg, display, modelAt) is not { } model) { damaged++; continue; }
            IReadOnlyList<int> instances;
            try { instances = reg.ChildOffsets(model); }
            catch (InvalidDataException) { damaged++; continue; }
            foreach (var at in instances)
            {
                ct.ThrowIfCancellationRequested();
                if (++read > MaxScreens) { capped = true; break; }
                if (Child(reg, model, at) is not { } screen) { damaged++; continue; }
                byte[]? edid = null;
                RawKey? times = null;
                try
                {
                    edid = Sub(reg, screen, "Device Parameters")?.Value("EDID")?.Data;
                    if (Sub(reg, screen, "Properties") is { } all) times = Sub(reg, all, PropertySet);
                }
                catch (InvalidDataException) { damaged++; }   // the row stays, with what was read
                sink.Add(Event(reg, item, Leaf(model.Path), screen, edid, times, ref unknownForm, ref badTimes));
                result.Records++;
            }
        }
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(damaged, "cheie", "chei")} despre ecrane nu {(damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte)",
                "Pot lipsi ecrane sau date despre ele", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (unknownForm > 0)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(unknownForm, "ecran are", "ecrane au")} date de identificare (EDID) care nu au forma cunoscută și nu au fost citite",
                "Producătorul, numele și seria lor lipsesc din rândul lor", "Valoarea EDID din registrul copiat, cu altă unealtă", "Posibil"));
        if (badTimes > 0)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(badTimes, "ecran are", "ecrane au")} în registru o oră care nu poate fi reală (în afara calendarului, dinaintea anului {MinYear} sau din viitor)",
                "Ora aceea nu este folosită; numărul scris în registru este păstrat în rândul ecranului", "", "Nu"));
        if (capped)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxScreens)} de ecrane în registru; restul nu au fost citite",
                "Ecranele de după limită lipsesc din cronologie", "Citirea cheii Enum\\DISPLAY din registrul copiat, cu altă unealtă", "Posibil"));
    }

    private static RawKey? Child(RawRegistry reg, RawKey parent, int offset)
    {
        try { return reg.ReadChild(parent, offset); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The subkey with this name among the first ones; found from its parent, so the time does not grow with the number of screens.</summary>
    private static RawKey? Sub(RawRegistry reg, RawKey parent, string name)
    {
        foreach (var at in reg.ChildOffsets(parent).Take(MaxChildren))
            if (reg.ChildName(at).Equals(name, StringComparison.OrdinalIgnoreCase)) return reg.ReadChild(parent, at);
        return null;
    }

    private static string Leaf(string path) => path[(path.LastIndexOf('\\') + 1)..];

    private static TimelineEvent Event(RawRegistry reg, EvidenceItem item, string model, RawKey screen, byte[]? edid, RawKey? times, ref int unknownForm, ref int badTimes)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool impossible = false;
        Timestamp Time(string id, string field)
        {
            byte[]? data = null;
            try { data = times is null ? null : Sub(reg, times, id)?.Value("")?.Data; }
            catch (InvalidDataException) { }   // one damaged time: the screen and the other times stay
            if (data is not { Length: >= 8 }) return Timestamp.Unknown();
            long ft = BinaryPrimitives.ReadInt64LittleEndian(data);
            if (ft == 0) return Timestamp.Unknown();
            var t = Timestamp.FromFileTime(ft, $"DEVPKEY {id}");
            bool real = t.Utc is { } utc && utc.Year >= MinYear && utc <= DateTimeOffset.UtcNow + RemoteToolLogText.FutureTolerance;
            impossible |= !real;
            fields[field] = real ? t.UtcIso : ft.ToString(CultureInfo.InvariantCulture);
            return real ? t : Timestamp.Unknown(ft.ToString(CultureInfo.InvariantCulture));
        }
        Timestamp install = Time("0064", "LastInstallUtc"), first = Time("0065", "FirstInstallUtc"), arrival = Time("0066", "LastArrivalUtc"), removal = Time("0067", "LastRemovalUtc");
        if (impossible) badTimes++;

        var id = edid is null ? null : ScreenIdentity.Read(edid, DateTime.UtcNow.Year);
        if (edid is not null && id is null) unknownForm++;
        var monitorId = RemoteToolLogText.Sane(model, MaxNameChars);
        bool noName = model.Equals(NoName, StringComparison.OrdinalIgnoreCase);
        bool builtIn = DeviceScope.IsLocalContainer(screen.Value("ContainerID")?.AsText ?? "");
        fields["MonitorId"] = monitorId;
        fields["InstanceId"] = $@"DISPLAY\{monitorId}\{RemoteToolLogText.Sane(Leaf(screen.Path), MaxNameChars)}";
        fields["BuiltIn"] = builtIn ? "true" : "";
        if (edid is not null) fields["EdidBytes"] = edid.Length.ToString(CultureInfo.InvariantCulture);
        if (id is not null)
        {
            fields["Maker"] = id.Maker; fields["ProductCode"] = id.ProductCode; fields["Name"] = id.Name; fields["Serial"] = id.Serial; fields["OtherText"] = id.OtherText;
            if (id.NoRealSerial.Length > 0) fields["SerialText"] = id.NoRealSerial;
            fields["YearMade"] = id.Year?.ToString(CultureInfo.InvariantCulture) ?? ""; fields["ChecksumValid"] = id.ChecksumValid ? "true" : "false";
        }

        // who the screen says it is
        var who = new List<string>();
        if (id is { Maker.Length: > 0 }) who.Add($"producător {id.Maker}");
        if (id is not null) who.Add($"cod de produs {id.ProductCode}");
        if (id is { Serial.Length: > 0 }) who.Add($"seria „{id.Serial}”");
        else if (id is { NoRealSerial.Length: > 0 }) who.Add($"fără o serie reală (producătorul a scris „{id.NoRealSerial}”)");
        if (id is { Year: { } year }) who.Add(id.YearOfModel ? $"model din {year}" : $"fabricat în {year}");
        var said = noName ? $"Un ecran care nu își spune numele ({NoName}; poate fi și o ieșire video fără niciun ecran)"
                 : $"Ecranul „{(id is { Name.Length: > 0 } ? id.Name : monitorId)}”";
        if (who.Count > 0) said += $" ({string.Join(", ", who)})";
        else if (edid is not null) said += " (datele lui de identificare nu au forma cunoscută)";
        else if (!noName) said += " (fără date de identificare în registru)";

        // when Windows noted it
        var when = new List<string>();
        if (arrival.Utc is { } a) when.Add($"ultima conectare {CaseClock.At(a)}");
        if (first.Utc is { } f) when.Add($"prima instalare {CaseClock.At(f)}");
        else if (install.Utc is { } i) when.Add($"ultima instalare {CaseClock.At(i)}");
        if (removal.Utc is { } r) when.Add($"ultima deconectare {CaseClock.At(r)}");
        var (time, semantics) = arrival.IsKnown ? (arrival, ArrivalTime) : first.IsKnown ? (first, FirstInstallTime) : install.IsKnown ? (install, InstallTime)
                              : (Timestamp.FromUtc(screen.LastWriteUtc, screen.LastWriteUtc.ToString("o", CultureInfo.InvariantCulture), "registry key LastWriteTime"), KeyTime);
        said += when.Count > 0 ? $", notat de Windows: {string.Join("; ", when)}." : ", notat de Windows fără ora conectării; ora rândului este cea la care a fost scrisă ultima dată cheia lui din registru.";
        if (impossible) said += " O oră scrisă în registru nu poate fi reală și nu este folosită.";
        if (id is { ChecksumValid: false }) said += " Suma de control a datelor ecranului este greșită, deci numele și seria pot fi greșite.";
        if (builtIn) said += " Windows îl ține ca parte a calculatorului, cum este de obicei ecranul încorporat al unui laptop.";
        return new TimelineEvent
        {
            Time = time, TimeSemantics = semantics, Source = EventSource, EvidenceId = item.EvidenceId, Path = "", Process = "",
            Summary = said + " Nu arată ce s-a văzut pe ecran și nici cine l-a legat.",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium, Locator = $@"SYSTEM\{screen.Path}", Fields = fields,
        };
    }
}
