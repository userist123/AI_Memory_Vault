using System.Buffers.Binary;
using System.Globalization;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// How many times a person used a program from the taskbar: <c>Explorer\FeatureUsage</c> of NTUSER.DAT (Windows 10 1903 and later), with AppSwitched (clicks that brought the window of a
/// running program to the front) and AppLaunch (starts of a program pinned there). The meanings are those published by Jai Minton (CrowdStrike), „How to Employ FeatureUsage for Windows 10
/// Taskbar Forensics”. One more trace that a program was used, beside UserAssist. The key keeps numbers, not times, so a row has no place in time.
/// </summary>
public static class TaskbarUsage
{
    public const string EventSource = "FeatureUsage";
    public const string UserKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage";
    /// <summary>Most programs read from one profile; the rest are reported as a gap.</summary>
    public const int MaxPrograms = 2_000;
    public const string NoTime = "no time of its own (FeatureUsage keeps only a number)";
    private const string Switched = "AppSwitched", Launched = "AppLaunch";
    private const int MaxNameChars = 1_024;

    /// <param name="resolve">Turns the name of a known folder at the start of a path („{GUID}\…”) into the folder, as for UserAssist.</param>
    /// <param name="account">The profile the hive belongs to.</param>
    public static void Read(RawRegistry reg, Func<string, string> resolve, string account, string owner, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var programs = new Dictionary<string, (uint Switched, uint Launched)>(StringComparer.OrdinalIgnoreCase);
        int damaged = 0;
        bool capped = false;
        foreach (var feature in new[] { Switched, Launched })
        {
            if (reg.OpenKey($@"{UserKey}\{feature}") is not { } key) continue;   // older Windows, or a person who never used the taskbar: nothing is claimed
            foreach (var v in key.Values)
            {
                ct.ThrowIfCancellationRequested();
                if (v.Name.Length == 0 || v.Name.StartsWith("*PID", StringComparison.OrdinalIgnoreCase)) continue;   // a window without the name of its program
                if (v.Data.Length != 4) { damaged++; continue; }
                uint n = BinaryPrimitives.ReadUInt32LittleEndian(v.Data);
                if (n == 0) continue;
                bool known = programs.TryGetValue(v.Name, out var had);
                if (!known && programs.Count == MaxPrograms) { capped = true; continue; }
                programs[v.Name] = feature == Switched ? (n, had.Launched) : (had.Switched, n);
            }
        }
        foreach (var (name, n) in programs)
        {
            ct.ThrowIfCancellationRequested();
            var full = RemoteToolLogText.Sane(resolve(name), MaxNameChars);
            bool path = full.Contains('\\');
            var program = path && WinPath.GetFileName(full) is { Length: > 0 } file ? file : full;
            var how = new List<string>();
            if (n.Switched > 0) how.Add($"fereastra lui a fost adusă în față {Often(n.Switched)}");
            if (n.Launched > 0) how.Add($"a fost pornit {Often(n.Launched)}");
            sink.Add(new TimelineEvent
            {
                Time = Timestamp.Unknown(), TimeSemantics = NoTime, Source = EventSource, EvidenceId = item.EvidenceId, User = owner, Path = path ? full : "", Process = program,
                Summary = $"Programul {full}, folosit de pe bara de activități în profilul „{account}”: {string.Join(" și ", how)}. Windows ține numai numărul, fără ore.",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium, Locator = $@"NTUSER\{UserKey}\{(n.Switched > 0 ? Switched : Launched)}\{RemoteToolLogText.Sane(name, MaxNameChars)}",
                Fields = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["Account"] = account, ["SwitchCount"] = n.Switched.ToString(CultureInfo.InvariantCulture), ["LaunchCount"] = n.Launched.ToString(CultureInfo.InvariantCulture),
                },
            });
            result.Records++;
        }
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(damaged, "valoare", "valori")} despre folosirea barei de activități nu {(damaged == 1 ? "are" : "au")} forma cunoscută",
                "Pot lipsi programe folosite de pe bara de activități", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (capped)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxPrograms)} de programe folosite de pe bara de activități; restul nu au fost citite",
                "Programele de după limită lipsesc", "Citirea cheii FeatureUsage din registrul copiat, cu altă unealtă", "Posibil"));
    }

    private static string Often(uint n) => (n == 1 ? "" : "de ") + RoText.Times(n);
}
