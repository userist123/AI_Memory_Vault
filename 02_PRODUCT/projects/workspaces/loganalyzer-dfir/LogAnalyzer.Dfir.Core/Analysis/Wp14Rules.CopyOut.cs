using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// MEDIA-COPY-COMMAND: a command that packs or copies files onto a drive letter that belonged to a removable medium (T1052.001), read from process command lines
/// (Security 4688, Sysmon 1), PowerShell script blocks (4104), transcripts and typed history, and the Run dialog. The record shows the command, never that the files reached the
/// medium. What is known about the letter at that hour is said: a medium that was connected then, a letter that was removable at another time, or nothing at all.
/// </summary>
public static partial class Wp14Rules
{
    public const string CopyOutRule = "MEDIA-COPY-COMMAND";

    /// <summary>A connection with no recorded removal counts as open for this long: an older one proves nothing about the hour of the command.</summary>
    private static readonly TimeSpan OpenConnection = TimeSpan.FromHours(12);
    /// <summary>A file opened from a removable volume with this letter, this close to the command, shows what the letter was then.</summary>
    private static readonly TimeSpan NearShortcut = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan OneCopySession = TimeSpan.FromHours(3);

    /// <summary>What the case knows about the drive letter when the command was given. OtherPlace: a removable medium had the letter, on a computer of the case that is not known to be this one.</summary>
    internal enum LetterKnown { Connected, OtherTime, OtherPlace, Unknown }

    private sealed record CopyHit(TimelineEvent E, DateTimeOffset? At, string User, string Channel, CopyCommand Command);

    /// <summary>Two records of the same words by two people are two acts; a record without an account, or with a SID only, does not tell them apart.</summary>
    private static bool OtherAccount(CopyHit a, CopyHit b)
    {
        string x = PlainPhrases.ShortAccount(a.User), y = PlainPhrases.ShortAccount(b.User);
        return x.Length > 0 && y.Length > 0 && !x.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !y.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !x.Equals(y, StringComparison.OrdinalIgnoreCase);
    }

    public static List<Finding> CopyOut(IReadOnlyList<TimelineEvent> events, Func<string> nextId, Wp14Input input)
    {
        var c = new Ctx(events, nextId, input, input.Data ?? Wp14Data.Default);
        var o = new List<Finding>();
        var hits = CopyHits(events).Where(h => h.Command.DestinationLetter is { Length: 1 } d && d != "C" && d != h.Command.SourceLetter).ToList();
        if (hits.Count == 0) return o;
        var removable = RemovableLetterSet(c);
        var shortcuts = events.Where(e => e.Source is "LNK" or "JumpList" && F(e, "DriveType").Length > 0 && PathLetter(e.Path).Length > 0).ToList();
        foreach (var s in shortcuts.Where(e => F(e, "DriveType").Equals("REMOVABLE", StringComparison.OrdinalIgnoreCase))) removable.Add(PathLetter(s.Path));
        // a letter the case knows only as a fixed, network or optical drive is not a removable medium: nothing to say about it
        var otherDrive = shortcuts.Select(e => PathLetter(e.Path)).Where(l => !removable.Contains(l)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // with several computers in the case: the letters of removable media whose computer is not known (a copied registry, the shortcuts, what the application read)
        var somewhere = c.Stations.Several ? RemovableLetterSet(c, c.Sticks.Unplaced) : [];
        if (c.Stations.Several) somewhere.UnionWith(shortcuts.Where(e => F(e, "DriveType").Equals("REMOVABLE", StringComparison.OrdinalIgnoreCase)).Select(e => PathLetter(e.Path)));

        (LetterKnown Known, string Why) What(string letter, DateTimeOffset? at, StationName host)
        {
            var mine = c.Sticks.Of(host).Where(m => m.Letter.Equals(letter, StringComparison.OrdinalIgnoreCase)).ToList();
            bool whose = c.Stations.Key(host).Length > 0;   // asked with several computers: a name that fits two of them says as little as none
            if (whose) host = c.Stations.Name(host);
            // the stick of another computer says nothing about the letter on this one
            if (c.Stations.Several && mine.Count == 0 && removable.Contains(letter) && (!whose || somewhere.Contains(letter)))
                return (LetterKnown.OtherPlace, $"litera {letter}: a fost a unui suport amovibil pe un calculator din caz, dar probele nu arată {(whose ? $"că acela este {host}" : "pe care calculator s-a dat comanda" + c.Stations.FitsSeveral(host))}");
            if (!removable.Contains(letter) || c.Stations.Several && mine.Count == 0)
                return (LetterKnown.Unknown, $"probele nu arată ce era unitatea {letter}:{(whose ? $" pe calculatorul {host}" : "")} (suport amovibil, alt disc sau folder din rețea)" +
                                             (c.Stations.FitsSeveral(host) is { Length: > 0 } several ? $" și nici pe care calculator s-a dat comanda{several}" : ""));
            if (at is not { } t)
                return (LetterKnown.OtherTime, $"litera {letter}: a fost a unui suport amovibil pe această stație{(mine.Count > 0 ? $" ({string.Join(", ", mine.Take(3).Select(MediumText))})" : "")}, dar ora comenzii nu este înregistrată, deci nu se poate spune dacă suportul era conectat atunci");
            if (MediumAt(mine, letter, t) is var (medium, k))
                return (LetterKnown.Connected, $"după legătura dintre literă și suport păstrată de Windows, litera {letter}: era a suportului amovibil {medium}, conectat " + (k.DisconnectUtc is { } r ? CaseClock.Between(k.ConnectUtc, r) : $"la {Time(k.ConnectUtc)} (scoaterea lui nu este înregistrată)"));
            var near = shortcuts.Where(e => c.Stations.Same(RecordStations.Of(e), host) && T(e) is { } x && (x - t).Duration() <= NearShortcut && PathLetter(e.Path).Equals(letter, StringComparison.OrdinalIgnoreCase)
                                            && F(e, "DriveType").Equals("REMOVABLE", StringComparison.OrdinalIgnoreCase)).OrderBy(e => (T(e)!.Value - t).Duration()).FirstOrDefault();
            if (near is not null) return (LetterKnown.Connected, $"litera {letter}: era a unui suport amovibil: {(near.Source == "LNK" ? "o scurtătură Windows" : "lista de fișiere recente")} din {Time(T(near))} trimite la „{WinPath.GetFileName(near.Path)}” de pe ea");
            var gone = mine.SelectMany(m => Connections(m).Select(k => (M: m, K: k))).Where(x => x.K.DisconnectUtc is { } r && r < t).OrderByDescending(x => x.K.DisconnectUtc).FirstOrDefault();
            return (LetterKnown.OtherTime, $"litera {letter}: a fost a unui suport amovibil pe această stație, dar probele nu arată că era și la ora comenzii" + (gone.M is not null ? $" (suportul {MediumText(gone.M)} fusese scos la {Time(gone.K.DisconnectUtc)})" : ""));
        }

        // the same command seen by several sources is one act; a source without an hour (the typed history) takes the hour the others give
        var acts = new List<(List<CopyHit> Hits, DateTimeOffset? At, LetterKnown Known, string Why)>();
        foreach (var same in hits.GroupBy(h => (h.Command.Kind, h.Command.Destination.ToLowerInvariant(), h.Command.Source.ToLowerInvariant())).SelectMany(g => c.Stations.Split(g, h => h.E)))
        {
            var timed = same.Where(h => h.At is not null).OrderBy(h => h.At).ToList();
            var untimed = same.Where(h => h.At is null).ToList();
            var times = new List<List<CopyHit>>();
            foreach (var h in timed)
                if (times.Count > 0 && h.At - times[^1][^1].At <= TimeSpan.FromMinutes(2) && !OtherAccount(h, times[^1][0])) times[^1].Add(h); else times.Add([h]);
            foreach (var h in untimed)
                if (times.FirstOrDefault(x => !OtherAccount(h, x[0])) is { } sameAct) sameAct.Add(h); else times.Add([h]);
            foreach (var x in times) { var (known, why) = What(same.First().Command.DestinationLetter, x.FirstOrDefault(h => h.At is not null)?.At, HostOf(x)); acts.Add((x, x.FirstOrDefault(h => h.At is not null)?.At, known, why)); }
        }

        foreach (var g in acts.Where(a => a.Known != LetterKnown.Unknown || !otherDrive.Contains(a.Hits[0].Command.DestinationLetter))
                              .GroupBy(a => (Letter: a.Hits[0].Command.DestinationLetter, a.Known, Station: c.Stations.Key(HostOf(a.Hits)), User: a.Hits.Select(h => PlainPhrases.ShortAccount(h.User)).FirstOrDefault(u => u.Length > 0)?.ToLowerInvariant() ?? ""))
                              .OrderBy(g => g.Key.Known).ThenBy(g => g.Key.Letter, StringComparer.Ordinal))
        {
            // commands more than three hours apart are separate acts; the ones without an hour stand together
            var ordered = g.OrderBy(a => a.At ?? DateTimeOffset.MaxValue).ToList();
            var session = new List<(List<CopyHit> Hits, DateTimeOffset? At, LetterKnown Known, string Why)>();
            foreach (var a in ordered)
            {
                if (session.Count > 0 && g.Key.Known != LetterKnown.Unknown && ((a.At is null) != (session[^1].At is null) || a.At - session[^1].At > OneCopySession)) { o.Add(CopyFinding(c, session)); session.Clear(); }
                session.Add(a);
            }
            o.Add(CopyFinding(c, session));
        }
        o = c.Stations.Place(o, events);
        var remote = RemoteSessionLimit.Of(events);
        foreach (var f in o) RemoteSessionLimit.Say(f, remote);
        return o;

        StationName HostOf(List<CopyHit> act) => act.Select(h => RecordStations.Of(h.E)).Where(h => h.Length > 0).OrderBy(h => c.Stations.Key(h).Length == 0).FirstOrDefault("");
    }

    /// <summary>The removable medium that had this letter and was connected at this time, with its connection; null when the case does not show one.</summary>
    /// <param name="host">The computer asked about; "" = whichever of the case.</param>
    internal static (string Medium, MediumConnection Connection)? MediumAt(IReadOnlyList<TimelineEvent> events, string letter, DateTimeOffset at, string host = "") =>
        MediumAt(host.Length == 0 ? ObservedUsb(events) : new StationMedia(events, new RecordStations(events)).Of(host), letter, at);

    private static (string Medium, MediumConnection Connection)? MediumAt(IEnumerable<Observed> media, string letter, DateTimeOffset at) => ConnectedAt(media, letter, at) is var (m, k) ? (MediumText(m), k) : null;

    private static (Observed Medium, MediumConnection Connection)? ConnectedAt(IEnumerable<Observed> media, string letter, DateTimeOffset at)
    {
        // of two media with the letter the one that connected last, as for the files; when neither came last, none
        var there = media.Where(m => m.Letter.Equals(letter, StringComparison.OrdinalIgnoreCase))
            .SelectMany(m => Connections(m).Where(k => k.ConnectUtc <= at && (k.DisconnectUtc is { } end ? at <= end : at - k.ConnectUtc <= OpenConnection)).TakeLast(1).Select(k => (Medium: m, Connection: k)))
            .OrderByDescending(x => x.Connection.ConnectUtc).Take(2).ToList();
        return there.Count == 0 || there.Count == 2 && there[0].Connection.ConnectUtc == there[1].Connection.ConnectUtc || LetterDenied(there[0].Medium, letter, at) ? null : there[0];
    }

    private static string MediumText(Observed m) => (m.Label.Length > 0 ? $"„{m.Label}”" : "fără nume") + (m.Serial.Length > 0 ? $" (seria {m.Serial})" : " (fără serie)");

    private static List<CopyHit> CopyHits(IReadOnlyList<TimelineEvent> events)
    {
        var hits = new List<CopyHit>();
        void Take(TimelineEvent e, string text, string user, string channel)
        {
            if (!CopyCommands.MayHold(text)) return;
            foreach (var x in CopyCommands.Read(text)) hits.Add(new(e, T(e), user, channel, x));
        }
        foreach (var p in ProcessStarts(events)) Take(p.Event, p.CommandLine, p.User, p.Event.EventId == "1" ? "Sysmon 1" : "Security 4688");
        foreach (var e in events)
        {
            if (Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) Take(e, F(e, "ScriptBlockText"), e.User, "PowerShell 4104");
            else if (e.EventId == "Command" && e.Source == "PowerShellTranscript") Take(e, F(e, "Command", "RawLine"), e.User, "transcrierea PowerShell");
            else if (e.EventId == "Command" && e.Source == "PsReadLineHistory") Take(e, F(e, "RawLine", "Command"), e.User.Length > 0 ? e.User : F(e, "Profile"), "istoricul comenzilor PowerShell");
            else if (e.Source == "RunMRU") Take(e, F(e, "Command"), e.User.Length > 0 ? e.User : F(e, "Account"), "fereastra Executare (Win+R)");
        }
        return hits;
    }

    private static Finding CopyFinding(Ctx c, IReadOnlyList<(List<CopyHit> Hits, DateTimeOffset? At, LetterKnown Known, string Why)> acts)
    {
        var first = acts[0].Hits[0];
        var known = acts[0].Known;
        var letter = first.Command.DestinationLetter;
        var all = acts.SelectMany(a => a.Hits).ToList();
        var who = all.Select(h => h.User).FirstOrDefault(u => u.Length > 0) ?? "";
        var channels = all.Select(h => h.Channel).Distinct().ToList();
        var kinds = acts.Select(a => a.Hits[0].Command.Kind).Distinct().ToList();
        string Shown(string s) => PlainPhrases.Cut(LogAnalyzer.Dfir.Privacy.SecretMask.Apply(s.Trim().TrimEnd(',')), 120);
        string Target(CopyCommand x) => $"„{Shown(x.Destination)}”";
        string From(CopyCommand x) => x.Source.Length > 0 ? $"„{Shown(x.Source)}”" : "o sursă pe care comanda nu o spune";
        static string Verb(CopyKind k) => k switch { CopyKind.Pack => "pune într-o arhivă", CopyKind.Move => "mută", _ => "copiază" };
        var noun = kinds.Count > 1 ? "copiere" : kinds[0] switch { CopyKind.Pack => "arhivare", CopyKind.Move => "mutare", _ => "copiere" };
        var place = known switch { LetterKnown.Connected => "un suport amovibil", LetterKnown.OtherTime => $"unitatea {letter}:, folosită de suporturi amovibile",
            LetterKnown.OtherPlace => $"unitatea {letter}:, folosită de suporturi amovibile pe un calculator din caz", _ => $"unitatea {letter}:, despre care probele nu spun ce era" };
        var title = acts.Count == 1 ? $"Comandă de {noun} pe {place}: {Shown(first.Command.Destination)}" : $"{RoText.Count(acts.Count, "comandă", "comenzi")} de {noun} pe {place}" + (known == LetterKnown.Connected ? $" ({letter}:)" : "");
        var list = string.Join("; ", acts.Take(8).Select(a => $"{(a.At is null ? "oră neînregistrată" : Time(a.At))}: {a.Hits[0].Command.Program}, {From(a.Hits[0].Command)} către {Target(a.Hits[0].Command)}")) + (acts.Count > 8 ? $"; și încă {acts.Count - 8}" : "");
        var whys = acts.Select(a => a.Why).Distinct().ToList();
        var x0 = first.Command;
        var plain = $"a dat {(acts.Count == 1 ? "o comandă" : RoText.Count(acts.Count, "comandă", "comenzi"))} care {Verb(x0.Kind)} {From(x0)} {(x0.Kind == CopyKind.Pack ? "scrisă ca " : "către ")}{Target(x0)}" +
                    (acts.Count > 1 ? " și altele" : "") + known switch { LetterKnown.Connected => ", pe un suport amovibil", LetterKnown.OtherTime => $"; unitatea {letter}: a fost folosită de suporturi amovibile, dar nu se știe sigur dacă și atunci",
                        LetterKnown.OtherPlace => $"; pe un calculator din caz unitatea {letter}: a fost folosită de suporturi amovibile, dar probele nu arată dacă și pe acesta", _ => $"; probele nu spun ce era unitatea {letter}:" };
        var times = acts.Where(a => a.At is not null).Select(a => a.At!.Value).ToList();
        return Chan(c, CopyOutRule, title, known switch { LetterKnown.Connected => Sev(c, Severity.High), LetterKnown.OtherTime or LetterKnown.OtherPlace => Sev(c, Severity.Medium), _ => Severity.Info }, "PORTABLE STORAGE", string.Join(" / ", channels),
            $"comandă de {noun} către {Target(x0)}", times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null, who.Length > 0 ? who : UnknownWho, From(x0),
            known == LetterKnown.Connected ? "scriere pe suport cerută de comandă (rezultatul nu este în înregistrare)" : "scriere cerută de comandă; ce era unitatea atunci nu este dovedit", $"unitatea {letter}:",
            $"{(acts.Count == 1 ? "Comandă găsită" : "Comenzi găsite")} în {string.Join(", ", channels)}: {list}. Ce era unitatea: {string.Join("; ", whys.Take(4))}. " +
            "Înregistrarea arată că s-a dat comanda, nu că fișierele au ajuns pe suport: asta se vede doar pe suport.",
            "Comandă care împachetează, copiază sau mută fișiere, cu destinația pe " + (known == LetterKnown.Unknown ? "o unitate necunoscută în caz." : "litera unui suport amovibil."),
            ["O copie de siguranță sau un transfer aprobat folosește aceeași comandă.", "Comanda poate să fi dat eroare: rezultatul ei nu este în aceste înregistrări.", "Litera unei unități poate trece de la un suport la altul."],
            [.. all.Where(h => h.At is not null).Concat(all.Where(h => h.At is null)).Take(10).Select(h => Ref(h.E, $"{h.Channel}: {h.Command.Program} către {Shown(h.Command.Destination)}"))],
            all.Take(5).Select(h => $"{h.Channel} {h.E.Locator}".Trim()).ToList(), known == LetterKnown.Unknown ? "" : "T1052.001", SemanticType.Observation,
            known == LetterKnown.Connected ? Confidence.High : known is LetterKnown.OtherTime or LetterKnown.OtherPlace ? Confidence.Medium : Confidence.Low, Classification.Direct, plain);
    }
}
