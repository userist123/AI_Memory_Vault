using System;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services.Network
{
    /// <summary>
    /// A live alert in plain words (owner 2026-11-06: „ca la prosti”, who did what, no event codes and no attack-tool names): „Pe 6 noiembrie 2026, la
    /// ora 15:20, pe calculatorul LAB-WS01, utilizatorul cu contul „labadmin” a șters jurnalul „Windows PowerShell” (lista cu ce s-a făcut pe calculator).”
    /// What happened comes from the rule that judged the event (<see cref="EventRules"/>); here it gets its time, computer and account. The sentence never claims
    /// more than the event shows: a typed command is told as a typed command (its result is another event), an account that is only the run-as account of a service
    /// is not credited with installing it, and a field the event does not carry is left out (never „?”).
    /// </summary>
    public static class LivePlain
    {
        /// <summary>The sentence of a live alert, told on Romania's clock whatever the zone of this computer, and saying so.</summary>
        public static string InRomanianTime(DetectedIssue issue, ParsedEvent ev)
        {
            var sentence = Tell(issue, ev, LogAnalyzer.Dfir.Language.StationClock.Romania);
            return sentence.Length == 0 || ev.TimeCreated == default ? sentence : sentence + " (Ora din această frază este ora României.)";
        }

        public static string Tell(DetectedIssue issue, ParsedEvent ev, TimeZoneInfo zone)
        {
            string? F(string name) => EventFields.Xml(ev.XmlData, name);
            var when = ev.TimeCreated == default ? "" : PlainStory.When(new DateTimeOffset(ev.TimeCreated.ToUniversalTime(), TimeSpan.Zero), null, zone);
            var where = string.IsNullOrWhiteSpace(ev.MachineName) ? "" : $"pe calculatorul {ev.MachineName}";
            var who = Who(ev);
            string what = issue.IsTestAlert ? "A sosit un mesaj de TEST al alertelor; nu este o detecție și nu spune nimic despre starea calculatorului" : issue.MitreTechniqueId switch
            {
                // lab 2026-11-10: PowerShell Direct from the Hyper-V host leaves failed logons for this placeholder account inside the virtual machine
                "T1110.001" when string.Equals(F("TargetUserName"), FailedLogons.PowerShellDirectAccount, StringComparison.OrdinalIgnoreCase) =>
                    "gazda Hyper-V s-a conectat la această mașină virtuală prin PowerShell Direct; conexiunea lasă autentificări eșuate pentru contul tehnic „?<PSDirectVMLegacy>” (nu este o parolă ghicită; verificați dacă administrarea de pe gazdă era așteptată)",
                // the exact reason Windows writes for a name no account has: there is no password to mistype
                "T1110.001" when string.Equals(F("SubStatus"), "0xc0000064", StringComparison.OrdinalIgnoreCase) && F("TargetUserName") is { } nobody =>
                    $"Cineva a încercat de mai multe ori să intre cu numele „{EventFacts.Shown(nobody, 120)}”, pe care nu îl are niciun cont, de la {Source(F)} (poate este scris greșit într-un program, poate cineva încearcă nume la întâmplare)",
                "T1110.001" => $"Cineva a greșit de mai multe ori parola {(F("TargetUserName") is { } t ? $"contului „{EventFacts.Shown(t, 120)}”" : "unui cont")}, de la {Source(F)} (poate titularul și-a uitat parola, poate un program o folosește pe cea veche, poate cineva o ghicește)",
                "T1110.003" => $"Cineva a încercat fără reușită să intre cu multe conturi diferite, de la {Source(F)}",
                // the same rule that raised the alert says it in plain words
                { } technique when EventRules.Judge(ev) is { Plain.Length: > 0 } judged && judged.Technique == technique => judged.Plain.Replace(": {who}", ": " + PlainStory.Alone(who)).Replace("{who}", who),
                _ => $"calculatorul a semnalat: {Plainer(issue.Title)}",
            };
            var lead = string.Join(", ", new[] { when, where }.Where(s => s.Length > 0));
            if (lead.Length == 0) return Upper(what) + ".";
            return $"{lead}, {PlainStory.LowerFirst(what)}.";
        }

        private static string Who(ParsedEvent ev)
        {
            var (name, sid) = (EventFacts.ActorName(ev), EventFacts.ActorSid(ev));
            if (EventFacts.IsSystemAccount(sid, name)) name = sid == "S-1-5-7" ? "ANONYMOUS LOGON" : "SYSTEM";
            // the event names no account but gives its identifier: saying that nothing shows the account would be wrong
            else if (name is null && sid is not null && sid != "S-1-0-0") return $"contul cu identificatorul {EventFacts.Shown(sid, 80)}";
            return PlainStory.Who(name ?? "", null, ev.MachineName ?? "");
        }

        private static string Source(Func<string, string?> f) =>
            f("WorkstationName") is { } ws ? $"calculatorul {EventFacts.Shown(ws, 60)}" + (f("IpAddress") is { } ip ? $" (adresa {EventFacts.Shown(ip, 60)})" : "") : f("IpAddress") is { } a ? $"adresa {EventFacts.Shown(a, 60)}" : "o sursă necunoscută";   // whoever knocks chooses these names

        // the title without its icon, the „ALERTĂ …:” prefix and the bracketed tool names
        private static string Plainer(string title)
        {
            var t = Regex.Replace(title ?? "", @"^[^\p{L}\[]+", "");
            t = Regex.Replace(t, @"^ALERTĂ \p{L}+:\s*", "");
            t = Regex.Replace(t, @"\s*\([^)]*\)", "");
            return PlainStory.WithoutTechnicalTerms(t);
        }

        private static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }
}
