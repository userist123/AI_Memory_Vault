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

        /// <summary>
        /// Why Windows refused a logon whose password was right: password expired or to be changed, account disabled or expired, wrong hours, wrong station, logon type not
        /// granted. Such refusals (a service with an expired password makes thousands) are not guessed passwords.
        /// </summary>
        private static readonly HashSet<string> NotAWrongPassword = new(StringComparer.OrdinalIgnoreCase)
            { "0xc0000071", "0xc0000224", "0xc0000072", "0xc0000193", "0xc000006f", "0xc0000070", "0xc000015b" };

        /// <summary>The name PowerShell Direct tries first inside a virtual machine: no account has it.</summary>
        internal const string PowerShellDirectAccount = "?<PSDirectVMLegacy>";

        public static bool Is(ParsedEvent e) => e.EventId == 4625 && EventFacts.From(e, "Security");

        // Status is the general reason (0xC000006D), SubStatus the exact one
        internal static bool HadRightPassword(ParsedEvent e) =>
            NotAWrongPassword.Contains(EventFacts.Field(e, "SubStatus", "Sub Status") ?? "") || NotAWrongPassword.Contains(EventFacts.Field(e, "Status", "Status") ?? "");

        internal static string? User(ParsedEvent e) => EventFacts.Field(e, "TargetUserName", "Account Name", "Account For Which Logon Failed");

        /// <summary>The address, or the name of the computer, from which the logon was tried; "" when the event shows neither (a logon at the station itself).</summary>
        internal static string Source(ParsedEvent e) =>
            EventFacts.Shown(EventFacts.Field(e, "IpAddress", "Source Network Address") ?? EventFacts.Field(e, "WorkstationName", "Workstation Name"), 120);

        private static string From(string source) => source.Length > 0 ? $"din sursa {source}" : "dintr-o sursă care nu apare în eveniment";
        private static string On(string machine) => machine.Length > 0 ? $"pe [{machine}]" : "pe o stație nenumită în eveniment";
        private static string Minutes => RoText.Minutes(Window.TotalMinutes);

        /// <param name="when">„în ultimele 10 minute”, or the ten minutes with their hours.</param>
        internal static EventJudgement OnManyAccounts(string machine, string source, int accounts, string when) => new(
            "Autentificări eșuate pe multe conturi, din aceeași sursă", "High", "T1110.003",
            $"{RoText.Capitalize(From(source))}, {On(machine)}, s-au încercat fără succes {RoText.Count(accounts, "cont diferit", "conturi diferite")} {when} (Security 4625).",
            "Așa arată încercarea acelorași parole pe multe conturi; la fel arată însă și un server prin care se conectează mulți utilizatori. " +
            "Verificați ce calculator este sursa și dacă vreunul din conturi a reușit apoi să intre (eveniment 4624).", "") { Item = From(source) };

        internal static EventJudgement OnOneAccount(string machine, string user, string source, int failures, string when)
        {
            var count = RoText.Count(failures, "autentificare eșuată", "autentificări eșuate");
            var name = EventFacts.Shown(user, 120);   // whoever knocks chooses the name: it is shown, never obeyed
            // lab 2026-11-10: PowerShell Direct from the Hyper-V host leaves failed logons for this placeholder account inside the virtual machine;
            // the alert stays (someone administers the machine from the host), but as a low one that says what it is
            return user.Equals(PowerShellDirectAccount, StringComparison.OrdinalIgnoreCase)
                ? new("Conexiuni PowerShell Direct de pe gazda Hyper-V", "Low", "T1110.001", $"Contul tehnic {name} a primit {count} {On(machine)} {when}.",
                      "Nu este un cont real și nu este o parolă ghicită: fiecare conexiune PowerShell Direct făcută de pe gazda Hyper-V lasă o astfel de urmă în mașina virtuală. " +
                      "Verificați cine administrează gazda și dacă aceste conexiuni erau așteptate.", "") { Item = name }
                : new("Autentificări eșuate repetate pentru același cont", "Medium", "T1110.001", $"Contul {name} a primit {count} {From(source)} {On(machine)} {when} (Security 4625).",
                      "Poate fi un utilizator care și-a uitat parola, un program care o mai folosește pe cea veche sau cineva care o ghicește. Întrebați titularul contului; dacă nu a fost el, tratați ca incident.",
                      "") { Item = $"contul {name}, {From(source)}" };
        }

        /// <summary>The failed logons of a whole session: the series, and what is left as one information per station.</summary>
        public static IEnumerable<(EventJudgement Judgement, IReadOnlyList<ParsedEvent> Events)> Judge(IEnumerable<ParsedEvent> events)
        {
            foreach (var station in events.Where(Is).GroupBy(e => e.MachineName ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var alone = new List<ParsedEvent>();
                foreach (var source in station.GroupBy(Source, StringComparer.OrdinalIgnoreCase))
                {
                    alone.AddRange(source.Where(HadRightPassword));
                    var wrong = source.Where(e => !HadRightPassword(e)).ToList();
                    var (accounts, from, to) = EventSeries.Busiest(wrong.Where(e => User(e) is not null).Select(e => (e.TimeCreated, User(e)!)), Window);
                    if (accounts >= ManyAccounts)
                    {
                        yield return (OnManyAccounts(station.Key, source.Key, accounts, During(from, to)), wrong);
                        continue;
                    }
                    foreach (var account in wrong.GroupBy(e => User(e) ?? "", StringComparer.OrdinalIgnoreCase))
                    {
                        var (failures, start, end) = EventSeries.Busiest(account.Select((e, i) => (e.TimeCreated, i.ToString())), Window);
                        if (account.Key.Length > 0 && failures >= SameAccount) yield return (OnOneAccount(station.Key, account.Key, source.Key, failures, During(start, end)), account.ToList());
                        else alone.AddRange(account);
                    }
                }
                if (alone.Count > 0) yield return (Alone(station.Key, alone), alone);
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
                (refused == 0 ? "" : $" {why} din alt motiv decât o parolă greșită (de exemplu parolă expirată, cont dezactivat sau stație nepermisă)."),
                $"O parolă greșită din când în când este obișnuită. Aplicația semnalează abia {SameAccount} încercări pentru același cont sau {ManyAccounts} conturi diferite, din aceeași sursă, în {Minutes}; încercările rare, întinse pe zile, nu se văd așa.", "");
        }
    }
}
