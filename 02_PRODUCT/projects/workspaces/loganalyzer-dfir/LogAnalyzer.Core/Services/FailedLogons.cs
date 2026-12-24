using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Failed logons (Security 4625). One of them is a mistyped password; they mean something only as a series, per station and per source. The live alerts (the last ten
    /// minutes) and the analysis of a session (the busiest ten minutes) have the same limits and the same words.
    /// </summary>
    public static class FailedLogons
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        public const int SameAccount = 5, ManyAccounts = 10;

        /// <summary>The reasons of a refusal that is not a wrong password nor an unknown name, as Windows writes them in Status / SubStatus.</summary>
        private static readonly Dictionary<string, string> OtherReasons = new(StringComparer.OrdinalIgnoreCase)
        {
            ["0xc000005e"] = "nu a fost găsit niciun controler de domeniu care să verifice", ["0xc0000234"] = "contul era blocat", ["0xc0000071"] = "parolă expirată",
            ["0xc0000224"] = "parola trebuie schimbată", ["0xc0000072"] = "cont dezactivat", ["0xc0000193"] = "cont expirat", ["0xc000006f"] = "în afara orelor permise",
            ["0xc0000070"] = "de pe o stație nepermisă", ["0xc000015b"] = "fel de conectare neacordat contului", ["0xc000006e"] = "restricție a contului",
        };

        /// <summary>The name PowerShell Direct tries first inside a virtual machine: no account has it.</summary>
        internal const string PowerShellDirectAccount = "?<PSDirectVMLegacy>";

        internal static bool IsLocked(ParsedEvent e) => Code(e).Equals("0xc0000234", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The refusals on a locked account divided in two: those that continue a guessing (the same source gave a wrong password for that account at most <see cref="Window"/>
        /// earlier), which belong to the series, and the others (a service that keeps trying after a lock, attempts on accounts locked by somebody else).
        /// </summary>
        private static (List<ParsedEvent> Continuing, List<ParsedEvent> Apart) Locked(IReadOnlyList<ParsedEvent> source, IReadOnlyList<ParsedEvent> wrong)
        {
            var times = wrong.Where(e => e.TimeCreated != default && User(e) is not null).GroupBy(e => User(e)!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(e => EventTimeText.ToUtc(e.TimeCreated)).Order().ToArray(), StringComparer.OrdinalIgnoreCase);
            var (continuing, apart) = (new List<ParsedEvent>(), new List<ParsedEvent>());
            foreach (var e in source.Where(IsLocked))
            {
                bool guessed = false;
                if (e.TimeCreated != default && User(e) is { } user && times.TryGetValue(user, out var before))
                {
                    var at = EventTimeText.ToUtc(e.TimeCreated);
                    int i = Array.BinarySearch(before, at);
                    if (i < 0) i = ~i - 1;   // the last wrong password before this event
                    guessed = i >= 0 && at - before[i] <= Window;
                }
                (guessed ? continuing : apart).Add(e);
            }
            return (continuing, apart);
        }

        internal static EventJudgement OnLockedAccounts(string machine, string source, int accounts, string when) => new(
            "Încercări pe multe conturi blocate, din aceeași sursă", "High", "T1110.003",
            $"{RoText.Capitalize(From(source))}, {On(machine)}, s-au încercat {RoText.Count(accounts, "cont diferit, deja blocat", "conturi diferite, deja blocate")}, {when} (Security 4625, contul era blocat). " +
            "Aplicația nu a văzut în același interval parole greșite din această sursă pentru aceste conturi.",
            "Poate fi cineva care încearcă o listă de conturi, inclusiv pe cele blocate, sau un server ori un program care folosește conturi blocate. Verificați ce calculator este sursa și de ce sunt conturile blocate.", "")
        { Item = From(source) };

        public static bool Is(ParsedEvent e) => e.EventId == 4625 && EventFacts.From(e, "Security");

        // Status is the general reason (0xC000006D), SubStatus the exact one; the latter counts when it says something
        private static string Code(ParsedEvent e)
        {
            var sub = EventFacts.Field(e, "SubStatus", "Sub Status");
            return sub is not null && !sub.Equals("0x0", StringComparison.OrdinalIgnoreCase) ? sub : EventFacts.Field(e, "Status", "Status") ?? "";
        }

        /// <summary>
        /// The refusal was for something else than a wrong password or an unknown name, so it is no guess: only 0xc000006a, 0xc0000064 and 0xc000006d without a more exact
        /// SubStatus count. An event that shows no code at all counts too.
        /// </summary>
        internal static bool HadRightPassword(ParsedEvent e) =>
            Code(e) is { Length: > 0 } code && !code.Equals("0x0", StringComparison.OrdinalIgnoreCase)
            && !code.Equals("0xc000006a", StringComparison.OrdinalIgnoreCase) && !code.Equals("0xc0000064", StringComparison.OrdinalIgnoreCase) && !code.Equals("0xc000006d", StringComparison.OrdinalIgnoreCase);

        private static string Reason(ParsedEvent e) => OtherReasons.TryGetValue(Code(e), out var reason) ? reason : $"alt cod: {EventFacts.Shown(Code(e), 20)}";

        internal static string? User(ParsedEvent e) => EventFacts.Field(e, "TargetUserName", "Account Name", "Account For Which Logon Failed");

        /// <summary>The address, or the name of the computer, from which the logon was tried; "" when the event shows neither (a logon at the station itself).</summary>
        internal static string Source(ParsedEvent e) =>
            EventFacts.Shown(EventFacts.Field(e, "IpAddress", "Source Network Address") ?? EventFacts.Field(e, "WorkstationName", "Workstation Name"), 120);

        private static string From(string source) => source.Length > 0 ? $"din sursa {source}" : "dintr-o sursă care nu apare în eveniment";
        private static string On(string machine) => machine.Length > 0 ? $"pe [{machine}]" : "pe o stație nenumită în eveniment";
        private static string Minutes => RoText.Minutes(Window.TotalMinutes);

        /// <param name="when">„în ultimele 10 minute”, or the ten minutes with their hours.</param>
        /// <param name="gotIn">Which of the accounts got in from the same source; "" where nobody looked for one (the live alerts).</param>
        internal static EventJudgement OnManyAccounts(string machine, string source, int accounts, string when, string gotIn = "") => new(
            "Autentificări eșuate pe multe conturi, din aceeași sursă", "High", "T1110.003",
            $"{RoText.Capitalize(From(source))}, {On(machine)}, s-au încercat fără succes {RoText.Count(accounts, "cont diferit", "conturi diferite")} {when} (Security 4625).{gotIn}",
            "Așa arată încercarea acelorași parole pe multe conturi; la fel arată însă și un server prin care se conectează mulți utilizatori. " +
            "Verificați ce calculator este sursa și dacă vreunul din conturi a reușit apoi să intre (eveniment 4624).", "") { Item = From(source) };

        /// <summary>Who can stand behind a logon that succeeds after wrong passwords, and what the reader does about it.</summary>
        internal const string WhoEntered = "Poate fi titularul, care și-a amintit parola, un program care o folosea pe cea veche și a primit-o pe cea nouă sau cineva care a ghicit-o.",
            AskTheOwner = "Întrebați titularul contului dacă el a intrat atunci. Dacă nu a fost el, schimbați parola contului, închideți sesiunile lui și verificați calculatorul de unde au venit încercările.";

        /// <summary>
        /// Somebody got in after a series of wrong passwords. The alerts, the scenarios and the logons to check all say it with these words and this severity, whoever it was: the log does not show it.
        /// </summary>
        internal static EventJudgement ThenEntered(SigmaCorrelationEngine.Entry entry)
        {
            var (success, logon, failures, earlier) = entry;
            var account = EventFacts.Shown(EventFacts.Account(logon.User, logon.Domain), 120);
            var sources = failures.Append(success).Select(Source).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var from = sources.Count > 1 ? $"din {RoText.Count(sources.Count, "sursă", "surse")}, printre care {sources[0]}" : sources is ["127.0.0.1" or "::1"] ? "chiar pe această stație" : From(sources.FirstOrDefault() ?? "");
            return new("Parole greșite urmate de o autentificare reușită a aceluiași cont", "High", "T1110.001",
                $"Cineva a intrat cu contul „{account}”, {On(OneLogon.Station(success.MachineName))}, după {RoText.Count(failures.Count, "parolă greșită încercată", "parole greșite încercate")} {from}. " +
                $"Au fost {RoText.Count(failures.Count, "autentificare eșuată", "autentificări eșuate")} (Security 4625), {EventSeries.Period(failures.Select(e => e.TimeCreated))}, " +
                $"apoi o autentificare reușită la {EventTimeText.Utc(EventTimeText.ToUtc(success.TimeCreated))}, {logon.How} (Security 4624)." +
                (earlier.Count == 0 ? "" : $" Înainte de acestea, contul mai avea {RoText.Count(earlier.Count, "autentificare eșuată", "autentificări eșuate")} din aceeași sursă, {EventSeries.Period(earlier.Select(e => e.TimeCreated))}."),
                $"{WhoEntered} {AskTheOwner}", "") { Item = $"contul {account}, {from}" };
        }

        /// <param name="onLocked">How many of the failures came when the account was already locked.</param>
        /// <param name="afterwards">What the events say about a logon of the account after the series; "" where nobody looked for one (the live alerts).</param>
        internal static EventJudgement OnOneAccount(string machine, string user, string source, int failures, string when, int onLocked = 0, string afterwards = "")
        {
            var count = RoText.Count(failures, "autentificare eșuată", "autentificări eșuate");
            var name = EventFacts.Shown(user, 120);   // whoever knocks chooses the name: it is shown, never obeyed
            // lab 2026-11-10: PowerShell Direct from the Hyper-V host leaves failed logons for this placeholder account inside the virtual machine;
            // the alert stays (someone administers the machine from the host), but as a low one that says what it is
            return user.Equals(PowerShellDirectAccount, StringComparison.OrdinalIgnoreCase)
                ? new("Conexiuni PowerShell Direct de pe gazda Hyper-V", "Low", "T1110.001", $"Contul tehnic {name} a primit {count} {On(machine)} {when}.",
                      "Nu este un cont real și nu este o parolă ghicită: fiecare conexiune PowerShell Direct făcută de pe gazda Hyper-V lasă o astfel de urmă în mașina virtuală. " +
                      "Verificați cine administrează gazda și dacă aceste conexiuni erau așteptate.", "") { Item = name }
                : new("Autentificări eșuate repetate pentru același cont", "Medium", "T1110.001", $"Contul {name} a primit {count} {From(source)} {On(machine)} {when} (Security 4625)." + (onLocked == 0 ? "" : $" Dintre acestea, {RoText.Number(onLocked)} au sosit când contul era deja blocat.") + afterwards,
                      "Poate fi un utilizator care și-a uitat parola, un program care o mai folosește pe cea veche sau cineva care o ghicește. Întrebați titularul contului; dacă nu a fost el, tratați ca incident.",
                      "") { Item = $"contul {name}, {From(source)}" };
        }

        /// <summary>
        /// The failed logons of a whole session: the series that ended with a logon of the same account, the series without one, and what is left as one information per station.
        /// </summary>
        /// <param name="events">The successful logons (4624) are read too: without them nobody can say how a series ended.</param>
        /// <param name="more">More of the session follows these events: nobody can say yet that an account did not get in after a series.</param>
        public static IEnumerable<(EventJudgement Judgement, IReadOnlyList<ParsedEvent> Events)> Judge(IEnumerable<ParsedEvent> events, bool more = false)
        {
            foreach (var station in events.Where(e => e.EventId == 4624 || Is(e)).GroupBy(e => OneLogon.Station(e.MachineName), StringComparer.OrdinalIgnoreCase))
            {
                var failed = station.Where(Is).ToList();
                if (failed.Count == 0) continue;
                var ended = new HashSet<ParsedEvent>(ReferenceEqualityComparer.Instance);
                foreach (var entry in SigmaCorrelationEngine.Entries([.. station.OrderBy(e => EventTimeText.ToUtc(e.TimeCreated))]))
                {
                    List<ParsedEvent> series = [.. entry.Earlier, .. entry.Failures];
                    ended.UnionWith(series);
                    yield return (ThenEntered(entry), [.. series, entry.Success]);
                }
                var entered = station.Where(e => e.EventId == 4624 && EventFacts.Logon(e) is not null).ToLookup(e => EventFacts.Logon(e)!.User, StringComparer.OrdinalIgnoreCase);
                var alone = new List<ParsedEvent>();
                foreach (var source in failed.GroupBy(Source, StringComparer.OrdinalIgnoreCase))
                {
                    var wrong = source.Where(e => !HadRightPassword(e)).ToList();
                    var (continuing, apart) = Locked(source.ToList(), wrong);
                    var (locked, lockedFrom, lockedTo) = EventSeries.Busiest(apart.Where(e => User(e) is not null).Select(e => (e.TimeCreated, User(e)!)), Window);
                    if (locked >= ManyAccounts) yield return (OnLockedAccounts(station.Key, source.Key, locked, During(lockedFrom, lockedTo)), apart);
                    var told = new HashSet<ParsedEvent>(locked >= ManyAccounts ? continuing.Concat(apart) : continuing, ReferenceEqualityComparer.Instance);
                    alone.AddRange(source.Where(e => HadRightPassword(e) && !told.Contains(e)));
                    wrong.AddRange(continuing);
                    var (accounts, from, to) = EventSeries.Busiest(wrong.Where(e => User(e) is not null).Select(e => (e.TimeCreated, User(e)!)), Window);
                    if (accounts >= ManyAccounts)
                    {
                        yield return (OnManyAccounts(station.Key, source.Key, accounts, During(from, to), GotIn(source.Key, wrong, from, to, entered)), wrong);
                        continue;
                    }
                    foreach (var account in wrong.Where(e => !ended.Contains(e)).GroupBy(e => User(e) ?? "", StringComparer.OrdinalIgnoreCase))
                    {
                        var (failures, start, end) = EventSeries.Busiest(account.Select((e, i) => (e.TimeCreated, i.ToString())), Window);
                        if (account.Key.Length > 0 && failures >= SameAccount) yield return (OnOneAccount(station.Key, account.Key, source.Key, failures, During(start, end), account.Count(e => IsLocked(e) && e.TimeCreated != default && EventTimeText.ToUtc(e.TimeCreated) is var at && at >= start && at <= end), Afterwards(end, entered.Count, entered[account.Key], more)), account.ToList());
                        else alone.AddRange(account);
                    }
                }
                if (alone.Count > 0) yield return (Alone(station.Key, alone), alone);
            }
        }

        /// <summary>Which of the many tried accounts got in from the same source, after its own failure and at most <see cref="Window"/> after the series; "" when none did or the source is not known.</summary>
        private static string GotIn(string source, IEnumerable<ParsedEvent> tried, DateTime from, DateTime to, ILookup<string, ParsedEvent> logons)
        {
            if (source.Length == 0) return "";
            bool Entered(string user, DateTime failed) => logons[user].Any(e => e.TimeCreated != default && EventTimeText.ToUtc(e.TimeCreated) is var at && at >= failed && at >= from && at <= to + Window && Source(e).Equals(source, StringComparison.OrdinalIgnoreCase));
            var names = tried.Where(e => e.TimeCreated != default && User(e) is not null).GroupBy(e => User(e)!, StringComparer.OrdinalIgnoreCase)
                .Where(g => Entered(g.Key, g.Min(e => EventTimeText.ToUtc(e.TimeCreated)))).Select(g => $"„{EventFacts.Shown(g.Key, 60)}”").ToList();
            return names.Count == 0 ? "" : $" Din aceeași sursă {(names.Count == 1 ? "a intrat apoi unul dintre ele" : $"au intrat apoi {RoText.Number(names.Count)} dintre ele")} (Security 4624): {string.Join(", ", names.Take(5))}{(names.Count > 5 ? " și altele" : "")}. " +
                "Întrebați titularii dacă ei au intrat atunci; dacă nu, schimbați parolele acestor conturi.";
        }

        /// <summary>The mild words are for a series nobody got in after, so the alert says what the events show about it: no logon of the account later, or the first one, which is not joined to the series.</summary>
        private static string Afterwards(DateTime end, int accountsEntered, IEnumerable<ParsedEvent> logons, bool more)
        {
            var known = logons.ToList();
            if (accountsEntered == 0 || known.Exists(e => e.TimeCreated == default)) return " Din evenimentele citite nu se poate spune dacă cineva a intrat după ele.";
            var next = known.Where(e => EventTimeText.ToUtc(e.TimeCreated) > end).MinBy(e => EventTimeText.ToUtc(e.TimeCreated));
            return next is null ? more ? " Jurnalul este foarte mare și a fost judecat pe părți: aici nu se spune dacă cineva a intrat mai târziu cu acest cont." : " După ele, contul nu mai are nicio autentificare reușită în evenimentele citite."
                : $" După ele, contul a intrat la {EventTimeText.Utc(EventTimeText.ToUtc(next.TimeCreated))}, {EventFacts.Logon(next)!.How}{(Source(next) is { Length: > 0 } source ? $", {From(source)}" : "")}.";
        }

        /// <summary>
        /// The logons of a session that is read in parts, the oldest first. Held are only those the series need: the refusals, the logons that can end one (<see cref="CanEndASeries"/>), those
        /// without a time, and one logon of each station (it shows where the station stands among the others, and that the log has logons at all). The judgements are those of the session in one
        /// piece.
        /// </summary>
        public sealed class InParts
        {
            /// <summary>When each account was last refused, and the first logon after that; when a source was last refused. In ticks, 0 = none.</summary>
            private readonly Dictionary<string, (long Refused, long Logon)> _accounts = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, long> _sources = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, (long Place, ParsedEvent Event)> _ofStation = new(StringComparer.OrdinalIgnoreCase);
            private List<(long Place, ParsedEvent Event)> _held = [];

            public int Count => _held.Count;

            /// <param name="part">Whole seconds of the session: a refusal can stand after a logon of the same instant.</param>
            /// <param name="place">Where its first event stands among all of the session; the others follow it.</param>
            public void Add(IReadOnlyList<ParsedEvent> part, long place)
            {
                foreach (var (e, i, at) in part.Select((e, i) => (e, i, At: EventTimeText.ToUtc(e.TimeCreated).Ticks)).Where(p => p.e.EventId == 4624 || Is(p.e)).OrderBy(p => p.At).ThenBy(p => p.e.EventId == 4624))
                {
                    var station = OneLogon.Station(e.MachineName);
                    if (Is(e))
                    {
                        _held.Add((place + i, e));
                        _accounts[$"{station}|{User(e)}"] = (at, 0);
                        _sources[$"{station}|{Source(e)}"] = at;
                    }
                    else if (EventFacts.Logon(e) is { } logon)
                    {
                        if (at == 0 || CanEndASeries(e, station, logon.User, at)) _held.Add((place + i, e));
                        if (!_ofStation.TryGetValue(station, out var first) || place + i < first.Place) _ofStation[station] = (place + i, e);
                    }
                }
            }

            /// <summary>
            /// A logon says something about the refusals before it when it is the first of its account after the last one, when it comes at most <see cref="Window"/> after that, or when its
            /// source was refused, with whatever account, in the last two windows (<see cref="GotIn"/>). A busy server has a million others, of accounts that mistyped their password once.
            /// </summary>
            private bool CanEndASeries(ParsedEvent logon, string station, string user, long at)
            {
                var account = $"{station}|{user}";
                if (!_accounts.TryGetValue(account, out var last)) return false;
                bool first = at > last.Refused && (last.Logon == 0 || last.Logon == at);
                if (first) _accounts[account] = (last.Refused, at);
                return first || at - last.Refused <= Window.Ticks || _sources.TryGetValue($"{station}|{Source(logon)}", out var refused) && at - refused <= 2 * Window.Ticks;
            }

            /// <param name="more">More of the session follows, but too many are held: the older ones are judged now. Those of the last minutes stay, because a logon that comes may end their series.</param>
            public IReadOnlyList<(EventJudgement Judgement, IReadOnlyList<ParsedEvent> Events)> Judge(bool more)
            {
                var now = _held;
                if (more && _held.Count > 0)
                {
                    static long At((long Place, ParsedEvent Event) held) => EventTimeText.ToUtc(held.Event.TimeCreated).Ticks;
                    var byTime = _held.OrderBy(At).ToList();
                    int cut = Math.Max(byTime.FindIndex(h => At(h) >= At(byTime[^1]) - 2 * Window.Ticks), byTime.Count / 2);
                    now = byTime.Where((h, i) => i < cut || h.Event.EventId == 4624).ToList();   // who got in after the cut counts for the refusals before it
                    _held = byTime.Skip(cut).ToList();
                }
                else _held = [];
                return FailedLogons.Judge(now.Concat(_ofStation.Values).DistinctBy(h => h.Place).OrderBy(h => h.Place).Select(h => h.Event).ToList(), more).ToList();
            }
        }

        private static string During(DateTime from, DateTime to) => $"în cel mult {Minutes}, {EventSeries.Period([from, to])}";

        private static EventJudgement Alone(string machine, List<ParsedEvent> events)
        {
            int refused = events.Count(HadRightPassword);
            var accounts = events.Select(e => User(e) ?? "cont nenumit").GroupBy(u => u, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => $"„{EventFacts.Shown(g.Key, 60)}” ({g.Count()})").ToList();
            var why = events.Count == 1 ? "A fost refuzată" : refused == events.Count ? "Toate au fost refuzate" : refused == 1 ? "Una dintre ele a fost refuzată" : $"{RoText.Number(refused)} dintre ele au fost refuzate";
            return new("Autentificări eșuate, sub pragul de alertă", "Info", "",
                $"{RoText.Capitalize(On(machine))}: {RoText.Count(events.Count, "autentificare eșuată", "autentificări eșuate")} (Security 4625), {EventSeries.Period(events.Select(e => e.TimeCreated))}. " +
                $"Conturi: {string.Join(", ", accounts.Take(8))}{(accounts.Count > 8 ? $" și încă {RoText.Number(accounts.Count - 8)}" : "")}." +
                (refused == 0 ? "" : $" {why} din alt motiv decât o parolă greșită: {string.Join(", ", events.Where(HadRightPassword).GroupBy(Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ({g.Count()})"))}."),
                $"O parolă greșită din când în când este obișnuită. Aplicația semnalează abia {SameAccount} încercări pentru același cont sau {ManyAccounts} conturi diferite, din aceeași sursă, în {Minutes}; încercările rare, întinse pe zile, nu se văd așa.", "");
        }
    }
}
