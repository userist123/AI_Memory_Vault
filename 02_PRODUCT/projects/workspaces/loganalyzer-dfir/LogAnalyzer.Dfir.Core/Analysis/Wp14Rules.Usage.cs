using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// WP14 usage of removable media: who used each medium (MountPoints2 per profile, interactive logon sessions) and which LNK / Jump List files name it.
/// One MEDIA-USAGE finding per medium, with the evidence it rests on. Ambiguity is listed, never resolved to one name.
/// </summary>
public static partial class Wp14Rules
{
    internal const string UsageRuleId = "MEDIA-USAGE";

    /// <summary>MEDIA-USAGE in plain words: who used the stick (only real accounts are named; Windows' own sessions are left out), or that this cannot be told.</summary>
    internal static string UsageStory(string stick, IReadOnlyList<string> accounts, bool ambiguous, bool direct, int openedFromStick, string host = "",
        IReadOnlyList<(DateTimeOffset At, IReadOnlyList<string> Accounts, bool Install)>? perConnection = null)
    {
        var real = accounts.Where(a => !PlainPhrases.IsStationAccount(a, host)).Select(PlainPhrases.ShortAccount).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var files = openedFromStick > 0 ? $"; pe calculator {(openedFromStick == 1 ? "a rămas o urmă despre un fișier" : $"au rămas {LogAnalyzer.Dfir.Language.RoText.Count(openedFromStick, "urmă", "urme")} despre fișiere")} de pe el" : "";
        // only a profile that mounted it (MountPoints2) makes the account the subject: a session merely open at the connection falls to the clause below
        // the sentence says when the stick was connected itself: the finding's first and last time span every trace it cites, never a time of use
        var per = (perConnection ?? []).Select(c => (c.At, Accounts: c.Accounts.Where(a => !PlainPhrases.IsStationAccount(a, host)).Select(PlainPhrases.ShortAccount)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList(), c.Install)).ToList();
        // a driver installation is not counted as a connection: it is said on its own
        var proven = per.Where(c => !c.Install).ToList();
        var connections = proven.Count;
        var installed = per.Any(c => c.Install) ? $"; driverul a fost instalat {PlainMoment(per.First(c => c.Install).At)}" : "";
        var ends = connections > 1 ? $"prima dată {PlainMoment(proven[0].At)}, ultima dată {PlainMoment(proven[^1].At)}" : "";
        var at = connections == 0 ? "" : connections == 1 ? $" {PlainMoment(proven[0].At)}" : $" de {LogAnalyzer.Dfir.Language.RoText.Times(connections)} ({ends})";
        if (real.Count == 1 && !ambiguous && direct)
            return $"a folosit stick-ul {PlainPhrases.Q(stick)}" + (connections == 0 ? "" : $", conectat{at}") + files;
        if (real.Count == 0) return $"Stick-ul {PlainPhrases.Q(stick)} a fost conectat{at}, dar nu se poate stabili cine l-a folosit" + files;
        // one real account beside Windows' own sessions: it is named, but not as the certain user (lab WS02: „conturile „labadmin”; care dintre ele”)
        // a profile that mounted it (MountPoints2) is not a session open at the connection: say which the evidence is (round-2 review)
        var covered = per.Count(c => c.Accounts.Count > 0);
        if (!direct && per.Count > 0 && real.Count > 0 && (per.Count > 1 || covered < per.Count))
        {
            static string Open(List<string> a) => a.Count == 1 ? $"era deschis doar contul {PlainPhrases.Q(a[0])}"
                : $"erau deschise conturile {PlainPhrases.List(a.Select(PlainPhrases.Q).ToList(), 5, ("cont", "conturi"))}";
            var known = per.Where(c => c.Accounts.Count > 0).ToList();
            // „la toate” only when each connection had the same accounts; otherwise each is told with its own
            var same = known.All(c => c.Accounts.SequenceEqual(known[0].Accounts, StringComparer.OrdinalIgnoreCase));
            var which = same && covered == per.Count && installed.Length == 0
                ? $"la toate {Open(known[0].Accounts)} ({ends})"
                : string.Join("; ", known.Take(4).Select(c => $"{(c.Install ? "la instalarea driverului" : "la cea de " + PlainMoment(c.At) + ",")} {Open(c.Accounts)}")) +
                  (known.Count > 4 ? $"; pentru încă {LogAnalyzer.Dfir.Language.RoText.Count(known.Count - 4, "conectare", "conectări")}, vezi detaliile constatării" : "");
            var rest = covered == per.Count ? "" : "; pentru celelalte momente probele nu arată ce cont era deschis";
            return $"Stick-ul {PlainPhrases.Q(stick)} are {LogAnalyzer.Dfir.Language.RoText.Count(connections, "conectare dovedită", "conectări dovedite")}{installed}; {which}{rest}; probele nu arată sigur cine l-a folosit" + files;
        }
        var connected = connections == 0 ? "" : $"; a fost conectat{at}";
        if (real.Count == 1) return direct
            ? $"Stick-ul {PlainPhrases.Q(stick)} a fost deschis din profilul contului {PlainPhrases.Q(real[0])}; probele nu arată sigur că el l-a folosit la această conectare" + connected + files
            : $"Stick-ul {PlainPhrases.Q(stick)} a fost conectat{at}{(connections == 1 ? "," : "")} când era deschis doar contul {PlainPhrases.Q(real[0])} (în afara conturilor proprii ale Windows); probele nu arată sigur că el l-a folosit" + files;
        if (direct) return $"Stick-ul {PlainPhrases.Q(stick)} a fost deschis din profilurile conturilor {PlainPhrases.List(real.Select(PlainPhrases.Q).ToList(), 5)}; nu se poate stabili sigur care dintre ele l-a folosit la această conectare" + connected + files;
        return $"Stick-ul {PlainPhrases.Q(stick)} a fost conectat{at}{(connections == 1 ? "," : "")} când erau deschise conturile {PlainPhrases.List(real.Select(PlainPhrases.Q).ToList(), 5)}; nu se poate stabili sigur care dintre ele l-a folosit" + files;
    }

    /// <summary>
    /// The accounts MEDIA-USAGE would list for a medium (profiles that mounted it, else the sessions open at the connection), and whether a profile mounted it
    /// directly (MountPoints2). The presence finding of the same medium names them the same way instead of „cineva”.
    /// </summary>
    internal static (List<string> Accounts, bool Direct) UsageAccounts(Ctx c, Observed m)
    {
        if (!c.Stations.Several) return UsageAccounts(c, m, c.Events);
        // a session of one computer says nothing about a connection on another one
        var each = c.Sticks.Each().SelectMany(s => s.Media.Where(x => x.Key == m.Key).Select(x => UsageAccounts(c, x, s.Events)))
            .Concat(c.Sticks.Unplaced.Where(x => x.Key == m.Key).Select(x => UsageAccounts(c, x, []))).ToList();
        return (each.SelectMany(a => a.Accounts).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList(), each.Any(a => a.Direct));
    }

    /// <param name="logons">The records of the computer on which the medium was connected.</param>
    private static (List<string> Accounts, bool Direct) UsageAccounts(Ctx c, Observed m, IReadOnlyList<TimelineEvent> logons)
    {
        if (m.Serial.Length == 0) return ([], false);
        var volumeToSerial = c.Events.Where(e => e.Source == "MountedVolume" && F(e, "VolumeGuid").Length > 0)
            .GroupBy(e => F(e, "VolumeGuid"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => MediaRegister.NormalizeSerial(F(g.First(), "Serial")), StringComparer.OrdinalIgnoreCase);
        var mounts = c.Events.Where(e => e.Source == "MountPoints2" && F(e, "VolumeGuid").Length > 0 && T(e) is not null)
            .Select(e => new VolumeMount(F(e, "Account"), F(e, "VolumeGuid"), T(e), e.EvidenceId)).ToList();
        var sessions = MediaUsageRules.PairSessions(logons.Where(e => Ev(e, "Security", 4624, 4634, 4647) && T(e) is not null).Select(e =>
        {
            var name = F(e, "TargetUserName");
            return new LogonRecord(F(e, "TargetLogonId", "LogonId"), name.Length > 0 && !PlainPhrases.IsOwnMachineOrWindows(name, e.Host) ? name : "", F(e, "LogonType"), T(e)!.Value, e.EventId == "4624");
        })).ToList();
        var connections = Connections(m);
        // no arrival: the profiles that mounted the volume still count, no session does (a removal is not a connection)
        var noArrival = connections.Count == 0;
        if (noArrival) connections = m.Times.Take(1).Select(t => new MediumConnection(t, null)).ToList();
        if (connections.Count == 0) return ([], false);
        var verdicts = MediaUsageRules.Attribute(m.Serial, connections, volumeToSerial, mounts, noArrival ? [] : sessions);
        return (verdicts.SelectMany(v => v.Accounts).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList(), verdicts.Any(v => v.Status == UsageStatus.Direct));
    }

    internal static void MediaUsageFindings(Ctx c, List<Finding> o)
    {
        // each computer with its own connections and sessions; a medium for which nothing says the computer has no session
        var media = c.Sticks.Each().SelectMany(s => s.Media.Select(m => (Medium: m, s.Events, s.Host))).Concat(c.Sticks.Unplaced.Select(m => (Medium: m, Events: (IReadOnlyList<TimelineEvent>)[], Host: "")))
            .Where(x => x.Medium.Serial.Length > 0).OrderBy(x => x.Medium.Times.DefaultIfEmpty(DateTimeOffset.MaxValue).Min()).ToList();
        if (media.Count == 0) return;

        // MountedDevices: volume GUID -> disk serial. The disk serial is not the volume serial that LNK files carry; that one comes from the boot record logged in 1006 (Observed.VolumeSerials).
        var volumeToSerial = c.Events.Where(e => e.Source == "MountedVolume" && F(e, "VolumeGuid").Length > 0)
            .GroupBy(e => F(e, "VolumeGuid"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => MediaRegister.NormalizeSerial(F(g.First(), "Serial")), StringComparer.OrdinalIgnoreCase);
        var mountEvents = c.Events.Where(e => e.Source == "MountPoints2" && F(e, "VolumeGuid").Length > 0 && T(e) is not null).ToList();
        var mounts = mountEvents.Select(e => new VolumeMount(F(e, "Account"), F(e, "VolumeGuid"), T(e), e.EvidenceId)).ToList();
        var logonsOf = media.Select(x => x.Events).Distinct().ToDictionary(events => events, events =>
        {
            var logons = events.Where(e => Ev(e, "Security", 4624, 4634, 4647) && T(e) is not null).ToList();
            return (logons, MediaUsageRules.PairSessions(logons.Select(e =>
            {
                var name = F(e, "TargetUserName");
                return new LogonRecord(F(e, "TargetLogonId", "LogonId"), name.Length > 0 && !PlainPhrases.IsOwnMachineOrWindows(name, e.Host) ? name : "", F(e, "LogonType"), T(e)!.Value, e.EventId == "4624");
            })).ToList());
        });
        var files = c.Events.Where(e => e.Source is "LNK" or "JumpList")
            .Select(e => new LinkedFile<TimelineEvent>(e, e.Path, F(e, "VolumeSerial"), F(e, "DriveType"), UsedAt(e)))
            .ToList();

        var observed = ObservedUsb(c.Events);
        foreach (var (m, events, host) in media)
        {
            var (logonEvents, sessions) = logonsOf[events];
            var connections = Connections(m);   // the window of a connection ends at its recorded removal, else at the next arrival
            var noArrival = connections.Count == 0;
            if (noArrival) connections = m.Times.OrderBy(t => t).Take(1).Select(t => new MediumConnection(t, null)).ToList();
            if (connections.Count == 0) continue;
            var arrivals = connections.Select(x => x.ConnectUtc).ToList();

            var verdicts = MediaUsageRules.Attribute(m.Serial, connections, volumeToSerial, mounts, noArrival ? [] : sessions);
            var volumes = volumeToSerial.Where(kv => kv.Value.Equals(m.Serial, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var links = noArrival ? [] : MediaUsageRules.Link<TimelineEvent>(m.VolumeSerials, m.Letter, connections, files).ToList();
            // a same-letter hint is listed only when the trace can be this medium's (not another stick's turn at the letter); one that carries another volume
            // serial than the medium's known ones stays listed, and is said not to be from that volume
            bool OtherVolume(FileLink<TimelineEvent> l) => m.VolumeSerials.Count > 0 && F(l.Item, "VolumeSerial").Trim() is { Length: > 0 } s && !m.VolumeSerials.Contains(s);
            if (m.Letter.Length > 0)
            {
                var onLetter = new LetterTraces(observed, c.Events, m.Letter);
                links.RemoveAll(l => l.Kind == FileLinkKind.SameLetterHint && !OtherVolume(l) && onLetter.Owner(l.Item)?.Key != m.Key);
            }
            // Nothing to say (no profile, no session, no linked file): no extra finding; the medium's own finding already reports the presence.
            if (links.Count == 0 && verdicts.All(v => v.Status == UsageStatus.NotAttributable)) continue;
            var strong = links.Count(l => l.Kind == FileLinkKind.OpenedFromMedium);
            var hints = links.Count - strong;

            var accounts = verdicts.SelectMany(v => v.Accounts).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
            var summary = verdicts.Any(v => v.Status == UsageStatus.Ambiguous) ? "ambiguu, mai mulți candidați"
                : verdicts.Any(v => v.Status == UsageStatus.Direct) ? "profil identificat (din registru)"
                : verdicts.Any(v => v.Status == UsageStatus.Inferred) ? "doar o presupunere"
                : "nu se poate atribui";
            var apart = InstallsApart(m);
            var lines = verdicts.Take(6).Select(v => $"{(noArrival ? "Ora conectării nu este cunoscută" : Time(v.Connection.ConnectUtc) + (apart.Contains(v.Connection.ConnectUtc) ? " (instalarea driverului)" : ""))} — {StatusWord(v.Status)}: {v.Reason}");
            var provenCount = verdicts.Count(v => !apart.Contains(v.Connection.ConnectUtc));
            var linkLines = links.Take(8).Select(l => $"{Time(l.WhenUtc)} {l.Path} — {(l.Kind == FileLinkKind.OpenedFromMedium ? "de pe acest suport, după seria volumului" : OtherVolume(l) ? "aceeași literă, dar altă serie de volum: nu este de pe volumul citit al acestui suport" : "doar aceeași literă (indiciu)")}");
            var serialText = string.Join(", ", m.VolumeSerials.OrderBy(v => v, StringComparer.OrdinalIgnoreCase));
            var noSerial = m.VolumeSerials.Count == 0
                ? "Seria volumului suportului (cea din scurtăturile LNK) nu este citită din sursele analizate (sectorul de boot logat în Partition/Diagnostic 1006 lipsește sau nu este recunoscut): " +
                  "legăturile sigure după serie nu pot fi făcute; sunt afișate doar indiciile după litera de unitate, care nu dovedesc nimic singure."
                : $"Seria volumului suportului este {serialText} (din sectorul de boot logat în Partition/Diagnostic 1006), dar nicio scurtătură nu o poartă: " +
                  "indiciile după litera de unitate nu dovedesc singure că fișierele sunt de pe acest suport.";
            var serialLine = m.VolumeSerials.Count == 0 ? "" : $" Seria volumului (din sectorul de boot logat în 1006): {serialText}.";

            var labelLine = VolumeLabels.Of(c.Events, m.VolumeSerials, usb => MediaRegister.NormalizeSerial(usb).Equals(m.Serial, StringComparison.OrdinalIgnoreCase));

            var desc = $"Suportul {(m.Serial)} ({(m.Letter.Length > 0 ? "litera " + m.Letter + ":" : "fără literă cunoscută")}): {(noArrival ? "nicio conectare cu oră dovedită" : LogAnalyzer.Dfir.Language.RoText.Count(provenCount, "conectare", "conectări") + (apart.Count > 0 ? " și instalarea driverului, spusă separat" : ""))}.{serialLine}{labelLine} " +
                       $"Cine a folosit: {summary}" + (accounts.Count > 0 ? $" ({string.Join(", ", accounts)})" : "") + ". " +
                       string.Join(" ", lines) + (verdicts.Count > 6 ? $" (și încă {LogAnalyzer.Dfir.Language.RoText.Count(verdicts.Count - 6, "conectare", "conectări")}, vezi evidența)." : "") + " " +
                       (links.Count == 0 ? "Fișiere legate de acest suport: niciunul găsit în scurtăturile LNK sau în Jump Lists."
                                         : $"Fișiere legate de acest suport: {strong} de pe acest suport, după seria volumului, {hints} doar aceeași literă (indiciu, nu dovadă). " +
                                           string.Join("; ", linkLines) + (links.Count > 8 ? $"; și încă {links.Count - 8}." : ".")) + " " +
                       (strong == 0 && links.Count > 0 ? noSerial : "");
            // only the logons of the time the medium was in use: a logon of another day says nothing about it (and would contradict the finding's own interval)
            var sessionLogons = logonEvents.Where(e => e.EventId == "4624" && MediaUsageRules.InteractiveLogonTypes.Contains(F(e, "LogonType"))
                && sessions.Any(x => x.LogonUtc == T(e) && x.Account.Length > 0 && arrivals.Any(a => x.LogonUtc <= a && (x.LogoffUtc is null || x.LogoffUtc >= a)) && accounts.Contains(x.Account, StringComparer.OrdinalIgnoreCase))).ToList();
            // a session opened before the medium arrived is cited in words, with its place in the log
            var before = sessionLogons.Where(e => T(e) < arrivals[0]).OrderByDescending(e => T(e)).Take(3).ToList();

            if (before.Count > 0)
                desc = desc.TrimEnd() + " Sesiuni deschise dinainte de conectare: " +
                       string.Join("; ", before.Select(e => $"{F(e, "TargetUserName")}, din {Time(T(e))} (Security 4624, {e.Locator})")) + ".";

            var cited = new List<(TimelineEvent Event, string What)>();
            cited.AddRange(mountEvents.Where(e => volumes.Contains(F(e, "VolumeGuid"))).Take(10).Select(e => (e, e.Summary)));
            cited.AddRange(c.Events.Where(e => e.Source == "MountedVolume" && volumes.Contains(F(e, "VolumeGuid"))).Take(5).Select(e => (e, e.Summary)));
            cited.AddRange(m.Events.Where(e => Ev(e, "Microsoft-Windows-Partition/Diagnostic", 1006)).Take(10).Select(e => (e, "Partition/Diagnostic 1006 (conectare)")));
            cited.AddRange(logonEvents.Where(e => T(e) >= arrivals[0] && T(e) <= arrivals[^1]).Take(10).Select(e => (e, $"{e.EventId} {F(e, "TargetUserName")} tip {F(e, "LogonType")} (sesiune la conectare)")));
            // first and last seen cover everything the finding cites, a shortcut with the hour of its use, not with that of the last change of its document (review R19B, 4)
            var seen = cited.Select(x => T(x.Event)).Where(t => t is not null).Select(t => t!.Value).Concat(links.Take(10).Select(l => l.WhenUtc)).Concat(arrivals).OrderBy(t => t).ToList();
            var outside = links.Take(10).Where(l => !Between(l.Item, seen[0], seen[^1])).Select(l => l.Item).ToList();
            desc = desc.TrimEnd() + OtherHour(outside);
            cited.AddRange(links.Take(10).Where(l => !outside.Contains(l.Item)).Select(l => (l.Item, $"{(l.Kind == FileLinkKind.OpenedFromMedium ? "legătură după serie" : OtherVolume(l) ? "aceeași literă, altă serie de volum" : "indiciu după literă")}: {l.Path}")));
            if (cited.Count == 0) cited.AddRange(ArrivalRecord(m, arrivals[0]).Select(e => (e, "conectarea suportului")));
            var refs = cited.Select(x => Ref(x.Event, x.What)).ToList();

            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = UsageRuleId,
                Title = $"Cine a folosit suportul {m.Serial}: {summary}",
                Severity = verdicts.Any(v => v.Status == UsageStatus.Ambiguous) ? Sev(c, Severity.Medium) : Severity.Low,
                Category = c.FindingCategory, Classification = Classification.Correlated, Confidence = Confidence.Medium,
                FirstSeenUtc = seen[0], LastSeenUtc = seen[^1], Host = host, User = string.Join(", ", accounts),
                PlainWhat = AsDevice(m, UsageStory(PlainName(Kind(m)), accounts, verdicts.Any(v => v.Status == UsageStatus.Ambiguous), verdicts.Any(v => v.Status == UsageStatus.Direct), strong, PlainPhrases.HostOf(c.Events),
                    noArrival ? [] : verdicts.Select(v => (v.Connection.ConnectUtc, (IReadOnlyList<string>)v.Accounts.ToList(), apart.Contains(v.Connection.ConnectUtc))).ToList()) + (noArrival ? "; ora conectării nu este cunoscută" : "")),
                Description = desc,
                ClassificationReason = "Corelație între registrul fiecărui profil (MountPoints2), MountedDevices, sesiunile de logon și scurtăturile LNK. " +
                                       "Nicio sursă nu spune singură cine a conectat stick-ul; regula arată ce se poate afirma și ce nu.",
                // „doar o presupunere” and „mai mulți candidați” are deductions, not something a source recorded
                SemanticType = verdicts.Any(v => v.Status is UsageStatus.Inferred or UsageStatus.Ambiguous) && verdicts.All(v => v.Status != UsageStatus.Direct) ? SemanticType.Inference : SemanticType.Observation,
                SupportingEvidence = refs,
                AlternativeExplanations =
                [
                    "MountPoints2 arată cine a montat volumul, nu ora conectării: un profil poate fi folosit de mai multe persoane.",
                    "O sesiune deschisă la conectare nu dovedește că persoana a conectat stick-ul.",
                    "Un fișier LNK poate fi creat la deschiderea unui fișier de pe un alt suport cu aceeași literă.",
                ],
            });
        }
    }

    private static string StatusWord(UsageStatus s) => s switch
    {
        UsageStatus.Direct => "un profil a montat volumul",
        UsageStatus.Inferred => "presupunere: o singură sesiune deschisă",
        UsageStatus.Ambiguous => "nu se poate stabili, mai mulți candidați",
        _ => "nu se poate atribui",
    };

    private static string Time(DateTimeOffset? t) => LogAnalyzer.Dfir.Language.CaseClock.At(t);

    private static DateTimeOffset? ParseIso(string s) =>
        DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
