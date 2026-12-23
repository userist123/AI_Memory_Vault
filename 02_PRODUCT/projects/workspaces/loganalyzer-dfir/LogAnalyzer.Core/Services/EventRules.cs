using LogAnalyzer.Dfir.Detection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// What one event shows: <see cref="Seen"/> is what was read (field and value), <see cref="Caution"/> what it does not prove and what to check, <see cref="Plain"/>
    /// the same in everyday words, with „{who}” where the account goes.
    /// </summary>
    public sealed record EventJudgement(string Title, string Severity, string Technique, string Seen, string Caution, string Plain)
    {
        /// <summary>What sets this event apart from others of the same kind: the command, the account, the service, the driver.</summary>
        public string Item { get; init; } = "";

        public string Explanation => $"{Seen} {Caution}".Trim();

        /// <summary>4 = Critical … 0 = Info.</summary>
        public int Rank => Severity switch { "Critical" => 4, "High" => 3, "Medium" => 2, "Low" => 1, _ => 0 };

        public DetectedIssue ToIssue(ParsedEvent ev) => new()
        {
            Title = Title, Severity = Severity, Explanation = Explanation, MitreTechniqueId = Technique, MitreTacticName = EventRules.TacticOf(Technique), RelatedEvents = [ev],
        };
    }

    /// <summary>
    /// The rules on one event, shared by the live alerts, the session analysis and the event explanations, so that the same event is never told in two ways. They read the
    /// facts of <see cref="EventFacts"/>: programs by their whole file name, arguments as whole words, scripts by what they do and without their comments. No rule looks
    /// for a word in the message of an event. An alert says what was seen and what that does not prove; „Critical” is kept for what has hardly any honest use.
    /// </summary>
    public static class EventRules
    {
        /// <param name="policy">Approved accounts and maintenance windows for clearing logs; null = no procedure profile.</param>
        public static EventJudgement? Judge(ParsedEvent e, LogMaintenancePolicy? policy = null)
        {
            if (!LastJudged.IsLong(e)) return JudgeText(e, policy);
            if (_last is { } last && last.Is(e, policy)) return last.Judged;
            var judged = JudgeText(e, policy);
            _last = new LastJudged(e, policy, LastJudged.Read(e), judged);
            return judged;
        }

        /// <summary>
        /// The live monitoring asks three times in a row about one event: for the alert, for its sentence and for what it repeats. A long text, which costs, is read once and not three
        /// times. An event that was changed in between, or another policy, is judged again.
        /// </summary>
        private sealed record LastJudged(ParsedEvent Event, LogMaintenancePolicy? Policy, (int, DateTime, string?, string?, string?, string?) AsRead, EventJudgement? Judged)
        {
            public bool Is(ParsedEvent ev, LogMaintenancePolicy? policy) => ReferenceEquals(Event, ev) && ReferenceEquals(Policy, policy) && AsRead == Read(ev);
            public static bool IsLong(ParsedEvent ev) => (ev.Message?.Length ?? 0) + (ev.XmlData?.Length ?? 0) >= 8000;

            /// <summary>Every field of an event that the rules read.</summary>
            public static (int, DateTime, string?, string?, string?, string?) Read(ParsedEvent ev) => (ev.EventId, ev.TimeCreated, ev.Message, ev.XmlData, ev.ProviderName, ev.MachineName);
        }

        [ThreadStatic] private static LastJudged? _last;

        private static EventJudgement? JudgeText(ParsedEvent e, LogMaintenancePolicy? policy)
        {
            if (EventFacts.Process(e) is { } process) return OfProcess(e, process, policy);
            if (EventFacts.Script(e) is { } script) return OfScript(e, script, policy);
            if (EventFacts.Service(e) is { } service) return OfService(e, service, e.EventId == 7045);
            if (EventFacts.LoadedDriver(e) is { } driver) return OfDriver(e, driver);
            if (EventFacts.Access(e) is { } access) return OfAccess(e, access);
            if (EventFacts.Membership(e) is { Added: true } change) return OfMembership(e, change);
            return e.EventId switch
            {
                4720 when EventFacts.From(e, "Security") => OfNewAccount(e),
                4740 when EventFacts.From(e, "Security") => OfLockout(e),
                4719 when EventFacts.From(e, "Security") => OfPolicyChange(e, policy),
                1102 or 104 when IsLogClear(e) => OfLogClear(e, policy),
                8 when EventFacts.From(e, "Sysmon") => OfRemoteThread(e),
                20101 or 20102 or 20103 or 20105 or 20107 or 20109 when EventFacts.From(e, "Triage") => OfCollectedRow(e),
                _ => null,
            };
        }

        /// <summary>An installed service, told even when no rule finds it odd: for System 7045 that is what <see cref="Judge"/> does; Security 4697 writes the same installation a second time.</summary>
        public static EventJudgement? NewService(ParsedEvent e) => EventFacts.Service(e) is { } service ? OfService(e, service, true) : null;

        /// <summary>A command on its own (a scheduled task, a Run key, a line of the PowerShell history): <see cref="EventJudgement.Seen"/> says only what the command asks for.</summary>
        public static EventJudgement? JudgeCommand(CommandFact command) =>
            Strongest(Command(command, 0).Concat(Protections(unread => ProtectionCommands.InText(command.Text, unread), command.Text, new(() => Shown(command)))));

        /// <summary>PowerShell text on its own.</summary>
        public static EventJudgement? JudgeScript(string text) => JudgeScript(new ScriptFact(text));

        private static EventJudgement? JudgeScript(ScriptFact s) => Strongest(Script(s, 0, false).Concat(Protections(unread => ProtectionCommands.InScript(s.Text, s.Continued, unread), s.Text)));

        /// <summary>The strongest of the rules that matched; the others are named in its text, so that nothing seen is lost.</summary>
        private static EventJudgement? Strongest(IEnumerable<EventJudgement> hits)
        {
            var all = hits.OrderByDescending(h => h.Rank).DistinctBy(h => h.Title).ToList();
            if (all.Count < 2) return all.FirstOrDefault();
            return all[0] with { Seen = $"{all[0].Seen} În același loc s-a mai găsit: {string.Join("; ", all.Skip(1).Select(h => $"„{h.Title}”"))}." };
        }

        // ================================================================ the event around the fact

        /// <summary>The CSV reader writes „necunoscută” where the table does not name the station (TriageCsvParser.UnknownStation).</summary>
        internal static string On(ParsedEvent e) => string.IsNullOrWhiteSpace(e.MachineName) || e.MachineName == "necunoscută" ? "Pe o stație nenumită în eveniment" : $"Pe [{e.MachineName}]";

        internal static string By(ParsedEvent e)
        {
            var actor = EventFacts.Actor(e) is { } account ? $"„{EventFacts.Shown(account, 120)}”" : null;
            if (EventFacts.StartedFor(e) is not { } target) return actor is null ? "" : $", din contul {actor}";
            var forWhom = $", pornit pentru contul „{EventFacts.Shown(target.Account, 120)}”";
            if (actor is null) return forWhom;
            var name = EventFacts.ActorName(e)!;
            return EventFacts.IsSystemAccount(EventFacts.ActorSid(e), name) || PlainStory.IsOwnMachineAccount(name, e.MachineName ?? "")
                ? $"{forWhom}, de Windows (contul {actor})" : $"{forWhom}, de contul {actor}";
        }

        private static EventJudgement? OfProcess(ParsedEvent e, EventFacts.ProcessStart p, LogMaintenancePolicy? policy)
        {
            var found = Command(p.Command, 0).Concat(Protections(unread => ProtectionCommands.InCommandLine(p.Command.Text, p.Image, p.Command.OriginalName, unread), p.Command.Text, new(() => Shown(p.Command))));
            if (IsConsoleFromServer(p))
            {
                var by = EventFacts.FileName(p.ParentImage);
                found = found.Append(new EventJudgement("Consolă de comandă pornită de un program Office sau de un server", "High", "T1059",
                    $"Programul {by} a pornit o consolă de comandă.",
                    "Așa arată un document sau o pagină de server care rulează comenzi, dar și unele macrocomenzi, suplimente și lucrări de administrare: verificați linia de comandă.",
                    $"programul {by} a pornit o consolă de comandă ({p.Command.Program}), pentru care evenimentul arată: {{who}}") { Item = Shown(p.Command) });
            }
            if (Strongest(found) is not { } hit) return null;
            if (hit.Technique == "T1070.001") hit = Planned(hit, e, policy);
            var program = p.Command.Program.Length > 0 ? p.Command.Program : "un program";
            var parent = EventFacts.FileName(p.ParentImage) is { Length: > 0 } f ? $", pornit de {f}" : "";
            var line = hit.Item.Length > 0 ? $"Comanda: „{hit.Item}”." : "Evenimentul nu conține linia de comandă.";
            if (EventFacts.StartedFor(e) is { } target && hit.Plain.Length > 0)
                hit = hit with { Plain = $"{hit.Plain}; programul a fost pornit pentru contul „{EventFacts.Shown(target.Name, 120)}”" };
            return hit with { Seen = $"{On(e)} a pornit {program}{By(e)}{parent} ({p.Where}). {line} {hit.Seen}" };
        }

        private static readonly string[] ServerParents = ["w3wp.exe", "sqlservr.exe", "winword.exe", "excel.exe", "powerpnt.exe", "outlook.exe", "httpd.exe", "nginx.exe"];
        private static readonly string[] Consoles = ["cmd.exe", "powershell.exe", "pwsh.exe", "whoami.exe"];

        /// <summary>A console started by an Office program or a web or database server, both by the whole file name.</summary>
        public static bool IsConsoleFromServer(EventFacts.ProcessStart p) =>
            ServerParents.Contains(EventFacts.FileName(p.ParentImage), StringComparer.OrdinalIgnoreCase) && p.Command.Is(Consoles);

        private static EventJudgement? OfScript(ParsedEvent e, ScriptFact s, LogMaintenancePolicy? policy)
        {
            if (JudgeScript(s) is not { } hit) return null;
            if (hit.Technique == "T1070.001") hit = Planned(hit, e, policy);
            return hit with { Seen = $"{On(e)} PowerShell a înregistrat un script (evenimentul 4104). Fragmentul care contează: „{hit.Item}”. {hit.Seen}" };
        }

        // ================================================================ commands

        private static readonly string[] PowerShellPrograms = ["powershell.exe", "pwsh.exe", "pwsh.dll"];

        /// <summary>Tools that raise the rights of a service account to SYSTEM.</summary>
        private static readonly string[] PotatoTools =
            ["printspoofer.exe", "printspoofer32.exe", "printspoofer64.exe", "juicypotato.exe", "juicypotatong.exe", "godpotato.exe", "godpotato-net2.exe", "godpotato-net35.exe",
             "godpotato-net4.exe", "roguepotato.exe", "sweetpotato.exe", "efspotato.exe", "badpotato.exe", "localpotato.exe", "sharpefspotato.exe", "coercedpotato.exe", "sigmapotato.exe",
             "rottenpotato.exe"];

        /// <summary>Tools made only for reading passwords out of the memory of LSASS.</summary>
        private static readonly string[] PasswordDumpers =
            ["mimikatz.exe", "mimikatz32.exe", "mimikatz64.exe", "nanodump.exe", "nanodump.x64.exe", "nanodump.x86.exe", "dumpert.exe", "handlekatz.exe", "handlekatz_x64.exe", "safetydump.exe",
             "sharpdump.exe", "pypykatz.exe", "ppldump.exe", "ppldump64.exe", "lsassdump.exe"];

        private static readonly string[] Browsers = ["chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "msedgewebview2.exe"];
        private static readonly string[] BrowserPasswordFiles = ["login data", "login data for account", "logins.json", "key4.db"];
        private static readonly string[] ScriptFiles = [".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh"];
        private static readonly string[] ProgramFiles = [".exe", ".dll", ".scr", ".com", ".sys", ".ps1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta"];
        private static readonly string[] InlineCode = ["javascript:", "vbscript:", "about:"];
        private static readonly string[] CertificateFiles = [".crl", ".crt", ".cer", ".p7b", ".p7c", ".sst", ".stl"];

        /// <summary>The programs these rules know, without extension: what a script starts is judged by the same rules.</summary>
        private static readonly HashSet<string> KnownPrograms = new(
            new[] { "vssadmin", "wmic", "bcdedit", "wbadmin", "certutil", "mshta", "wscript", "cscript", "curl", "powershell", "pwsh", "cmd", "rundll32", "net", "net1", "whoami", "wevtutil", "procdump",
                    "procdump64", "psexec", "psexec64", "regsvr32", "inveigh", "responder", "ntlmrelayx", "python", "python3", "py", "copy", "xcopy", "robocopy", "esentutl", "sqlite3" }
                .Concat(PotatoTools.Concat(PasswordDumpers).Select(t => t[..^4])), StringComparer.OrdinalIgnoreCase);

        private const string LogClearCaution = "Golirea poate fi mentenanță planificată sau ascundere de urme după compromitere; necesită verificare: nu există profil de procedură care să arate dacă a fost planificată. " +
                                               "Rezultatul comenzii nu se vede în acest eveniment.";
        private const string BackupCaution = "Programele care criptează fișierele pentru răscumpărare fac acest pas înainte de criptare; îl face uneori și un administrator. " +
                                             "Evenimentul arată comanda, nu rezultatul ei: verificați cine a dat-o și dacă mai există copiile.";
        private const string ToolNameCaution = "Numele fișierului nu dovedește ce este programul: verificați amprenta fișierului și cine l-a adus pe stație.";

        private static IEnumerable<EventJudgement> Command(CommandFact c, int depth)
        {
            if (depth > 4) yield break;   // a command inside a command inside …: deep enough for every real case
            foreach (var inner in c.Nested())
                foreach (var hit in Command(inner, depth + 1)) yield return hit;
            if (c.Is(PowerShellPrograms))
                foreach (var hit in PowerShell(c, depth)) yield return hit;

            EventJudgement Hit(string severity, string technique, string title, string what, string caution, string plain) => new(title, severity, technique, what, caution, plain) { Item = Shown(c) };

            // ---- backups and recovery (T1490)
            if (c.Is("vssadmin.exe") && c.Has("delete") && c.Has("shadows") && !c.HasOption("shadow", "oldest"))   // one copy by its number, or the oldest one, is ordinary upkeep
                yield return c.HasOption("all") && c.HasOption("quiet")
                    ? Hit("Critical", "T1490", "Comandă de ștergere a tuturor copiilor de umbră, fără confirmare (pas făcut și de programele Ransomware)",
                          "Comanda cere ștergerea tuturor copiilor de umbră (copiile de siguranță făcute de Windows), fără să mai întrebe.", BackupCaution, DeletedBackups)
                    : Hit("High", "T1490", "Comandă de ștergere a copiilor de umbră", "Comanda cere ștergerea copiilor de umbră (copiile de siguranță făcute de Windows).", BackupCaution, DeletedBackups);
            if (c.Is("wmic.exe") && c.Has("shadowcopy", "win32_shadowcopy") && c.Has("delete") && !c.Has("where"))
                yield return Hit("High", "T1490", "Comandă de ștergere a copiilor de umbră", "Comanda cere, prin WMI, ștergerea tuturor copiilor de umbră (copiile de siguranță făcute de Windows).", BackupCaution, DeletedBackups);
            if (c.Is("vssadmin.exe") && c.Has("resize") && c.Has("shadowstorage") && Megabytes(c.Option("maxsize")) is < 1024)
                yield return Hit("Medium", "T1490", "Comandă care micșorează spațiul copiilor de umbră",
                    $"Comanda limitează la {c.Option("maxsize")} spațiul copiilor de umbră; sub o limită așa de mică Windows șterge copiile vechi.",
                    "Se face și pentru a elibera spațiu pe disc. Verificați dacă mai există copiile de care aveți nevoie.",
                    "{who} a dat o comandă care micșorează atât de mult locul copiilor de siguranță făcute de Windows, încât cele vechi se șterg");
            if (c.Is("bcdedit.exe") && (After(c, "recoveryenabled") is "no" or "off" or "false" or "0" || After(c, "bootstatuspolicy") is "ignoreallfailures"))
                yield return Hit("Medium", "T1490", "Comandă care oprește repararea automată a Windows",
                    "Comanda schimbă setările de pornire: Windows nu mai oferă repararea automată după o pornire nereușită.",
                    "Se face și la stațiile pregătite dintr-o imagine. Unele programe de criptare fac același lucru: verificați cine a cerut schimbarea.",
                    "{who} a dat comanda de oprire a reparării automate a Windows la pornirea calculatorului");
            if (c.Is("wbadmin.exe") && c.Has("delete") && c.Has("catalog"))
                yield return Hit(c.HasOption("quiet") ? "High" : "Medium", "T1490", "Comandă de ștergere a catalogului de backup Windows",
                    "Comanda cere ștergerea listei de backupuri făcute cu Windows Backup" + (c.HasOption("quiet") ? ", fără să mai întrebe." : "."),
                    "Microsoft o recomandă și pentru un catalog stricat. Programele care criptează fișierele o folosesc ca să îngreuneze recuperarea: verificați cine a dat comanda și dacă backupurile se pot citi.",
                    "{who} a dat comanda de ștergere a listei de copii de rezervă făcute cu Windows Backup; rezultatul nu se vede în acest eveniment");
            if (c.Is("wbadmin.exe") && c.Has("delete") && c.Has("backup", "systemstatebackup") && c.Option("keepversions") == "0")
                yield return Hit("Medium", "T1490", "Comandă de ștergere a tuturor backupurilor Windows", "Comanda cere ștergerea backupurilor făcute cu Windows Backup, fără să păstreze vreo versiune.", BackupCaution,
                    "{who} a dat comanda de ștergere a tuturor copiilor de rezervă făcute cu Windows Backup; rezultatul nu se vede în acest eveniment");

            // ---- brought from the network, or run from where downloads land
            // „certutil -verifyctl” against Microsoft's own trust lists is what Windows administration does; only its host makes it ordinary
            if (c.Is("certutil.exe") && c.HasOption("urlcache", "verifyctl") && c.Args.FirstOrDefault(IsUrl) is { } address
                && (c.HasOption("urlcache") || !c.Args.Where(IsUrl).All(IsMicrosoft)))
            {
                bool certificate = HasExtension(UrlFile(address), CertificateFiles);   // the honest use: a revocation list or a certificate
                yield return Hit(certificate ? "Medium" : "High", "T1105", "Fișier adus din rețea cu unealta de certificate a Windows (certutil)",
                    $"Comanda cere aducerea fișierului de la adresa „{EventFacts.Shown(address, 200)}”.",
                    "Unealta este făcută pentru certificate; descărcarea altor fișiere cu ea este o cale cunoscută de a aduce programe rele, dar o folosesc uneori și administratorii. " +
                    "Evenimentul nu arată ce conține fișierul: verificați adresa și fișierul rezultat.",
                    "{who} a dat comanda de aducere a unui fișier din rețea, cu o unealtă Windows făcută pentru altceva (cale folosită și de programele rele)");
            }
            if (c.Is("regsvr32.exe") && c.Option("i") is { Length: > 0 } scriptlet
                && (scriptlet.Contains("://", StringComparison.Ordinal) || c.Args.Any(a => EventFacts.FileName(a).ToLowerInvariant() is "scrobj.dll" or "scrobj")))
                yield return Hit(scriptlet.Contains("://", StringComparison.Ordinal) ? "High" : "Medium", "T1218.010", "regsvr32 pornit ca să ruleze un script (scrobj.dll)",
                    "Comanda cere pornirea unui script prin regsvr32, cu opțiunea /i.",
                    "Înregistrarea obișnuită a unei biblioteci nu are nevoie de aceasta. Evenimentul nu arată ce face scriptul: verificați adresa sau fișierul.",
                    "{who} a dat o comandă care rulează un script printr-o unealtă Windows făcută pentru altceva (regsvr32)");
            if (c.Is("curl.exe") && c.Args.FirstOrDefault(IsUrl) is { } from && Saves(c) && (HasExtension(UrlFile(from), ProgramFiles) || c.Args.Any(a => !IsUrl(a) && HasExtension(a, ProgramFiles))))
                yield return Hit("Medium", "T1105", "Program sau script adus din rețea, din linia de comandă", $"Comanda aduce de la adresa „{EventFacts.Shown(from, 200)}” un fișier care se poate executa.",
                    "Așa se aduc și programele cinstite. Verificați adresa, cine a dat comanda și ce este fișierul.", "{who} a dat o comandă care aduce din rețea un program sau un script");
            if (c.Is("mshta.exe") && c.Args.Any(a => IsUrl(a) || InlineCode.Any(p => a.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
                yield return Hit("High", "T1218.005", "Cod pornit cu mshta dintr-o adresă de rețea sau direct din linia de comandă",
                    "Mshta execută codul din pagina sau din textul primit, cu drepturile utilizatorului.",
                    "Rareori este o aplicație internă a instituției; mai des este pasul următor după un mesaj înșelător. Evenimentul nu arată ce a făcut codul: verificați adresa și ce a pornit apoi.",
                    "{who} a pornit cu o unealtă Windows o pagină care poate rula comenzi pe calculator");
            if (c.Is("wscript.exe", "cscript.exe") && c.Args.FirstOrDefault(a => HasExtension(a, ScriptFiles)) is { } file && IsLandingFolder(file))
                yield return Hit("Medium", "T1204.002", "Script pornit din Descărcări sau din folderul temporar", $"Scriptul „{EventFacts.Shown(file, 200)}” a fost pornit din folderul în care ajung fișierele descărcate sau dezarhivate.",
                    "Așa lucrează și unele programe de instalare. Verificați ce face scriptul și de unde a venit fișierul.",
                    "{who} a pornit un script aflat printre fișierele descărcate sau temporare (așa ajunge uneori un program rău pe calculator)");

            // ---- passwords
            if (c.Is(PasswordDumpers))
                yield return Hit("High", "T1003.001", "Program cu numele unei unelte de extras parole", $"Fișierul „{c.Program}” are numele unei unelte făcute pentru citirea parolelor din memoria Windows.", ToolNameCaution,
                    "{who} a pornit un program cu numele unei unelte de citit parole");
            else if (!c.Is(SearchPrograms) && !c.Nested().Any() && c.Args.Any(PasswordToolModule.IsMatch))
                yield return Hit("High", "T1003.001", "Comandă pentru citirea parolelor din memorie", "Linia de comandă conține o comandă a uneltei Mimikatz, scrisă întreg („modul::comandă”).",
                    "Fișierul poate avea alt nume. Evenimentul nu arată dacă parolele au fost citite: verificați fișierul și cine l-a pornit.", "{who} a dat o comandă pentru citirea parolelor din memorie");
            if (c.Is("procdump.exe", "procdump64.exe", "procdump64a.exe") && c.Has("lsass", "lsass.exe"))
                yield return Hit("High", "T1003.001", "Comandă de copiere a memoriei procesului LSASS", "Comanda cere copierea într-un fișier a memoriei procesului care ține parolele (LSASS).",
                    "Se cere rar, la o cercetare făcută împreună cu Microsoft. Evenimentul nu arată dacă fișierul a fost creat: căutați fișierul și aflați cine l-a cerut.", "{who} a cerut copierea memoriei în care Windows ține parolele");
            if (c.Is("rundll32.exe") && MemoryDumpLibrary.IsMatch(c.Rest))
                yield return Hit("High", "T1003.001", "Comandă de copiere a memoriei unui proces, cu comsvcs.dll", "Comanda cere copierea într-un fișier a memoriei procesului al cărui număr este scris în ea.",
                    "Evenimentul nu spune ce proces are acel număr; metoda este folosită mai ales pentru procesul care ține parolele (LSASS). Verificați procesul și fișierul rezultat.", "{who} a cerut copierea memoriei unui program (cale folosită și pentru furtul parolelor)");
            if (!c.Is(Browsers) && c.Args.FirstOrDefault(IsBrowserPasswordFile) is { } store)
                yield return Hit("High", "T1555.003", "Fișierul cu parolele salvate în browser, folosit într-o comandă", $"Comanda lucrează cu fișierul „{EventFacts.Shown(store, 200)}”, în care browserul ține parolele salvate.",
                    "Se întâmplă și la mutarea unui profil pe alt calculator. Verificați cine a cerut comanda și unde a ajuns fișierul.", "{who} a dat o comandă asupra fișierului în care browserul ține parolele salvate");

            // ---- tools known by their file name
            if (c.Is(PotatoTools))
                yield return Hit("High", "T1134.001", "Program cu numele unei unelte de ridicare a drepturilor", $"Fișierul „{c.Program}” are numele unei unelte care ridică drepturile unui cont de serviciu la cele ale sistemului.", ToolNameCaution,
                    "{who} a pornit un program cu numele unei unelte de ridicare a drepturilor");
            if (c.Is("inveigh.exe", "ntlmrelayx.exe") || c.Is("responder.exe") && c.HasOption("i") || c.Is("python.exe", "python3.exe", "py.exe") && c.Args.Any(a => PoisonScripts.Contains(EventFacts.FileName(a), StringComparer.OrdinalIgnoreCase)))
                yield return Hit("High", "T1557.001", "Program cu numele unei unelte de capturat autentificări în rețea", "Programul sau scriptul pornit are numele unei unelte care răspunde în locul altor calculatoare, ca să primească autentificările lor.",
                    "Aplicația nu a observat trafic de rețea. " + ToolNameCaution, "{who} a pornit un program cu numele unei unelte de capturat autentificări din rețea");
            if (c.Is("psexec.exe", "psexec64.exe", "psexec.c"))
                yield return Hit("Medium", "T1569.002", "PsExec pornit aici: comenzi rulate pe alt calculator", "PsExec rulează comenzi pe alt calculator, prin rețea.",
                    "Este o unealtă Microsoft de administrare, folosită și de atacatori pentru a trece de la un calculator la altul. Verificați pe care calculator și ce comenzi s-au rulat.",
                    "{who} a pornit aici un program care rulează comenzi pe alt calculator, prin rețea; verificați pe care calculator și ce comenzi");
            if (c.Is("psexesvc.exe"))
                yield return Hit("Medium", "T1569.002", "Serviciul PsExec rulează aici: comenzi primite de la alt calculator", "Programul pornit este partea care primește comenzile trimise cu PsExec de pe alt calculator.",
                    "Este o unealtă Microsoft de administrare, folosită și de atacatori. Verificați de pe ce calculator s-a făcut conexiunea și ce comenzi s-au rulat.",
                    "S-a folosit pe acest calculator un program care rulează comenzi primite de la alt calculator, prin rețea; verificați de unde");

            // ---- accounts, rights, logs
            if (c.Is("whoami.exe") && c.HasOption("priv", "all", "groups"))
                yield return Hit("Low", "T1033", "Comandă care arată drepturile contului", "Comanda afișează drepturile sau grupurile contului cu care a fost dată.",
                    "O dau și administratorii, și programele de diagnosticare; singură nu este un semn de atac.", "{who} a verificat ce drepturi are contul");
            if (c.Is("net.exe", "net1.exe") && c.Args.Count > 0)
                foreach (var hit in Net(c)) yield return hit;
            if (c.Is("wevtutil.exe") && c.Args.Select((a, i) => (a, i)).FirstOrDefault(x => x.a.Length > 0 && x.a[0] is not ('/' or '-')) is { a: { } verb, i: var at }
                && (verb.Equals("cl", StringComparison.OrdinalIgnoreCase) || verb.Equals("clear-log", StringComparison.OrdinalIgnoreCase)))
                yield return TypedLogClear(c.Args.Skip(at + 1).FirstOrDefault(a => a.Length > 0 && a[0] is not ('/' or '-')), Shown(c));
        }

        private const string DefenderCaution = "Se face și la depanare sau la instalarea unor programe. Comanda arată cererea, nu rezultatul (Tamper Protection o poate refuza): " +
                                               "verificați evenimentele Microsoft Defender 5001 și 5007 de la aceeași oră și cine a cerut schimbarea.";
        private const string RecordingCaution = "Se face și la pregătirea unei stații sau la depanare. Comanda arată cererea, nu rezultatul: verificați ce jurnale și ce categorii de audit sunt active acum, " +
                                                "evenimentul Security 4719 de la aceeași oră și cine a cerut schimbarea.";
        private static readonly string[] ProgramExtensions = ["exe", "dll", "ps1", "bat", "cmd", "vbs", "js", "hta", "scr", "com", "msi"];

        /// <summary>
        /// The protections of the station switched off or weakened (T1562). Asked once for a whole text and not for each command found in it: which words of a text are
        /// commands is judged in one place, <see cref="ProtectionCommands"/>, for the session and the investigation alike.
        /// </summary>
        /// <param name="shown">What is shown of the command, made ready only when there is something to tell: hiding the passwords of a long text costs more than all its rules. Null = the statement that asks for the change.</param>
        private static IEnumerable<EventJudgement> Protections(Func<Action, IReadOnlyList<ProtectionChange>> read, string text, Lazy<string>? shown = null)
        {
            bool unread = false;
            foreach (var hit in Weakened(read(() => unread = true), shown)) yield return hit;
            // „nothing found” is never said of a text that was not followed to its end
            if (unread)
                yield return new EventJudgement("Comandă prea lungă sau prea încâlcită pentru a fi citită până la capăt", "Medium", "T1027",
                    "Textul este prea lung sau atât de încâlcit încât regulile aplicației nu l-au putut urmări până la capăt: ce cere el în întregime nu se știe.",
                    "Nu este o dovadă de atac, dar nici un semn că totul este în regulă: citiți textul întreg al evenimentului și verificați cine l-a rulat.",
                    "{who} a dat o comandă prea lungă sau prea încâlcită pentru a fi citită de aplicație până la capăt") { Item = shown?.Value ?? EventFacts.Shown(text) };
        }

        private static IEnumerable<EventJudgement> Weakened(IReadOnlyList<ProtectionChange> changes, Lazy<string>? shown)
        {
            foreach (var change in changes)
            {
                var item = shown?.Value ?? EventFacts.Shown(change.Written);
                // a command known only by its words, or one that may stand in a comment, is told with its doubt first
                var (doubt, unsure) = change.Doubt.Length == 0 ? ("", "") : change.Doubt == ProtectionCommands.PerhapsComment
                    ? ("Nu este sigur că este o comandă: textul poate fi doar o explicație (comentariu) din script, pentru că partea dinaintea lui nu este cunoscută. ", " (nu este sigur: textul poate fi doar o explicație din script)")
                    : ("Nu este sigur că a fost rulată: textul este prea lung sau prea încâlcit pentru a fi urmărit până la capăt, iar aplicația a recunoscut în el doar cuvintele comenzii. ", " (nu este sigur: aplicația a recunoscut doar cuvintele comenzii, într-un text prea încâlcit)");
                EventJudgement Hit(string severity, string technique, string title, string what, string caution, string plain) => new(title, severity, technique, what, doubt + caution, plain + unsure) { Item = item };
                if (change.Act == ProtectionAct.SwitchOff)
                    yield return Hit("High", "T1562.001", "Comandă de oprire a unei protecții Microsoft Defender", $"Comanda cere oprirea unei protecții a antivirusului („{change.Parameter}”).", DefenderCaution,
                        "{who} a dat o comandă de oprire a unei protecții a antivirusului Microsoft Defender");
                else if (change.Act == ProtectionAct.ExclusionAdded)
                {
                    // a whole drive, a folder anyone can write to or every program of a kind is another thing than the folder of a database
                    bool broad = change.Values.Any(v => change.Parameter == "ExclusionExtension" ? ProgramExtensions.Contains(v.TrimStart('*', '.'), StringComparer.OrdinalIgnoreCase)
                        : change.Parameter == "ExclusionPath" && (v.TrimEnd('\\', '/', '*', '.') is { Length: 2 } root && root[1] == ':' || EventFacts.IsUserFolder(v)));
                    yield return Hit(broad ? "High" : "Medium", "T1562.001", "Comandă de adăugare a unei excluderi în Microsoft Defender",
                        $"Comanda cere ca antivirusul să nu mai verifice: „{EventFacts.Shown(string.Join(", ", change.Values), 200)}” ({change.Parameter}).", DefenderCaution,
                        "{who} a dat o comandă care îi cere antivirusului Microsoft Defender să nu mai verifice anumite fișiere sau foldere");
                }
                else if (change.Act == ProtectionAct.ServiceStopped)
                    yield return Hit("High", "T1562.001", "Comandă de oprire sau dezactivare a unui serviciu Microsoft Defender", "Comanda cere oprirea, dezactivarea sau ștergerea unui serviciu al antivirusului.", DefenderCaution,
                        "{who} a dat o comandă de oprire a antivirusului Microsoft Defender");
                else if (change.Act == ProtectionAct.FirewallOff)
                    yield return Hit("High", "T1562.004", "Comandă de oprire a paravanului de protecție Windows", "Comanda cere oprirea paravanului de protecție (firewall).",
                        "Se face și la depanarea unei probleme de rețea. Comanda arată cererea, nu rezultatul: verificați starea paravanului și cine a cerut schimbarea.",
                        "{who} a dat o comandă de oprire a paravanului de protecție Windows");
                else if (change.Act == ProtectionAct.LogOff)
                {
                    var log = LogName(change.Values.FirstOrDefault());
                    yield return Hit("High", "T1562.002", "Comandă de oprire a unui jurnal de evenimente",
                        log.Length > 0 ? $"Comanda cere ca Windows să nu mai scrie în jurnalul „{log}”." : "Comanda cere oprirea serviciului care scrie jurnalele Windows.", RecordingCaution,
                        $"{{who}} a dat o comandă de oprire a {(log.Length > 0 ? $"jurnalului „{log}”" : "jurnalelor Windows")}: ce s-a făcut după ea poate lipsi din jurnal");
                }
                else if (change.Act == ProtectionAct.AuditOff)
                    yield return Hit("High", "T1562.002", "Comandă de oprire a auditului Windows", "Comanda cere ca Windows să nu mai înregistreze toate sau o parte din acțiunile făcute pe calculator.", RecordingCaution,
                        "{who} a dat o comandă de oprire a auditului Windows: ce s-a făcut după ea poate lipsi din jurnal");
                else if (change.Act == ProtectionAct.LogCleared)
                {
                    var clear = TypedLogClear(change.Values.FirstOrDefault(), item);
                    yield return clear with { Caution = doubt + clear.Caution, Plain = clear.Plain + unsure };
                }
            }
        }

        private const string DeletedBackups = "{who} a dat comanda de ștergere a copiilor de siguranță făcute de Windows (pas făcut și de virușii care cer răscumpărare, înainte de criptarea fișierelor); rezultatul nu se vede în acest eveniment";

        private static IEnumerable<EventJudgement> Net(CommandFact c)
        {
            var verb = c.Args[0].ToLowerInvariant();
            bool adds = c.Has("/add", "/ad");
            var names = c.Args.Skip(1).Where(a => !a.StartsWith('/')).ToList();
            var first = names.Count > 0 ? EventFacts.Shown(names[0], 60) : "";
            if (verb is "user" or "users" && adds)
                yield return new EventJudgement("Comandă de creare a unui cont de utilizator", "Medium", "T1136.001", $"Comanda cere crearea {(first.Length > 0 ? $"contului „{first}”" : "unui cont")}.",
                    "Rezultatul nu se vede în acest eveniment: un cont creat lasă evenimentul 4720. Crearea de conturi este și muncă obișnuită de administrare: verificați cererea pentru acest cont.",
                    $"{{who}} a dat comanda de creare a unui cont nou{(first.Length > 0 ? $" „{first}”" : "")} („net user … /add”); rezultatul nu se vede în acest eveniment") { Item = Shown(c) };
            else if (verb is "localgroup" or "group" && names.Count > 0)
            {
                bool administrators = AdministratorGroupNames.Contains(names[0]);
                var member = names.Count > 1 ? $"contului „{EventFacts.Shown(names[1], 60)}”" : "unui cont";   // „adăugarea contului X”, „adăugare a contului X”
                if (adds)
                    yield return new EventJudgement("Comandă de adăugare a unui cont într-un grup", administrators ? "Medium" : "Low", "T1098", $"Comanda cere adăugarea {member} în grupul „{first}”.",
                        "Rezultatul nu se vede în acest eveniment: o adăugare reușită lasă evenimentul 4732, 4728 sau 4756. Verificați cererea pentru această schimbare.",
                        $"{{who}} a dat comanda de adăugare a {member} în grupul „{first}”; rezultatul nu se vede în acest eveniment") { Item = Shown(c) };
                else if (administrators && names.Count == 1)
                    yield return new EventJudgement("Comandă care arată membrii grupului de administratori", "Low", "T1033", $"Comanda afișează membrii grupului „{first}”.",
                        "O dau și administratorii, și programele de diagnosticare; singură nu este un semn de atac.", "{who} a verificat cine sunt administratorii") { Item = Shown(c) };
            }
        }

        /// <summary>The names under which the administrators' groups are typed; an event names the group by its SID, a command only by its name.</summary>
        private static readonly HashSet<string> AdministratorGroupNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "administrators", "administratori", "administratoren", "administrateurs", "administradores", "amministratori", "rendszergazdák",
            "domain admins", "domänen-admins", "admins du domaine", "enterprise admins", "organisations-admins", "schema admins", "schema-admins",
        };

        /// <summary>Programs that look for a word in files: the word is not a command.</summary>
        private static readonly string[] SearchPrograms = ["findstr.exe", "find.exe", "grep.exe", "rg.exe"];

        private static readonly string[] PoisonScripts = ["responder.py", "multirelay.py", "ntlmrelayx.py", "smbrelayx.py"];

        // „sekurlsa::logonpasswords” at the start of a word, alone or with its arguments („lsadump::dcsync /user:x”), never inside an address or a file name
        private static readonly Regex PasswordToolModule = new(@"^[\s']*(?:(?:sekurlsa|lsadump)::\w+|privilege::debug|token::elevate|kerberos::(?:golden|ptt|list|ask)|vault::cred|dpapi::(?:masterkey|cred|chrome))(?=[\s']|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // rundll32 comsvcs.dll, MiniDump 624 C:\x.dmp full; the same function by its number: #24, #+000024
        private static readonly Regex MemoryDumpLibrary = new(@"comsvcs(?:\.dll)?[""']?\s*(?:,\s*)?[""']?(?:minidump|#[+-]?0*24\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The word after another one („recoveryenabled no”), in small letters.</summary>
        private static string? After(CommandFact c, string word)
        {
            for (int i = 0; i + 1 < c.Args.Count; i++)
                if (c.Args[i].Equals(word, StringComparison.OrdinalIgnoreCase)) return c.Args[i + 1].ToLowerInvariant();
            return null;
        }

        /// <summary>„401MB”, „1GB”; null for a percentage, UNBOUNDED or anything else.</summary>
        private static double? Megabytes(string? size)
        {
            var m = Regex.Match(size ?? "", @"^(\d{1,12})\s*(KB|MB|GB|TB|B)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!m.Success) return null;
            double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return m.Groups[2].Value.ToUpperInvariant() switch { "KB" => n / 1024, "MB" => n, "GB" => n * 1024, "TB" => n * 1024 * 1024, _ => n / 1024 / 1024 };
        }

        private static bool IsUrl(string word) => word.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || word.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || word.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase);
        private static bool IsMicrosoft(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
            && new[] { "microsoft.com", "windowsupdate.com" }.Any(d => u.Host.Equals(d, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

        /// <summary>The program is on a share of a computer (<c>\\host\ADMIN$\x.exe</c>).</summary>
        internal static bool RunsFromShare(CommandFact c) => EventFacts.Folder(c.Image).StartsWith(@"\\", StringComparison.Ordinal);

        private static string UrlFile(string url) => url.Split('?', '#')[0];
        private static bool HasExtension(string file, string[] extensions) => extensions.Any(x => file.Trim('"', '\'').EndsWith(x, StringComparison.OrdinalIgnoreCase));

        /// <summary>curl keeps what it brings: -o file, -O, --output, a redirect, or -OutFile when PowerShell runs its own „curl”.</summary>
        private static bool Saves(CommandFact c) => c.Rest.Contains('>') || c.Args.Any(a => a.StartsWith("--output", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--remote-name", StringComparison.OrdinalIgnoreCase)
            || a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains('o', StringComparison.OrdinalIgnoreCase));

        /// <summary>The folders where downloaded and unpacked files land.</summary>
        private static bool IsLandingFolder(string file)
        {
            var folder = EventFacts.Folder(file) + "\\";
            return folder.Contains(@"\DOWNLOADS\") || folder.Contains(@"\APPDATA\LOCAL\TEMP\") || folder.Contains(@"\WINDOWS\TEMP\") || folder.StartsWith(@"%TEMP%\") || folder.StartsWith(@"%TMP%\");
        }

        private static bool IsBrowserPasswordFile(string word)
        {
            if (!BrowserPasswordFiles.Contains(EventFacts.FileName(word), StringComparer.OrdinalIgnoreCase)) return false;
            var folder = EventFacts.Folder(word) + "\\";
            return folder.Contains(@"\USER DATA\") || folder.Contains(@"\FIREFOX\PROFILES\");
        }

        private static string Shown(CommandFact c) => EventFacts.Shown(c.Text);

        // ================================================================ PowerShell

        private static readonly char[] Dashes = ['-', '/', '\u2013', '\u2014', '\u2015'];   // PowerShell takes the long dashes too

        /// <summary>What powershell.exe was told to run; any beginning of a parameter name is accepted („-enc”, „-e”), as PowerShell does.</summary>
        internal static (string? Encoded, string? Command) PowerShellArguments(CommandFact c)
        {
            for (int i = 0; i < c.Args.Count; i++)
            {
                var a = c.Args[i];
                bool Begins(string parameter, int least) => a.TrimStart(Dashes) is var name && name.Length >= least && parameter.StartsWith(name, StringComparison.OrdinalIgnoreCase);
                if (a.Length < 2 || !Dashes.Contains(a[0])) return (null, string.Join(' ', c.Args.Skip(i)));   // the first word that is not a parameter starts the command
                if (Begins("encodedcommand", 1) || Begins("ec", 2)) return (i + 1 < c.Args.Count ? c.Args[i + 1] : null, null);
                if (Begins("command", 1)) return (null, string.Join(' ', c.Args.Skip(i + 1)));
                if (Begins("file", 1)) return (null, null);
                if (ParametersWithValue.Any(p => Begins(p, 2)) || Begins("windowstyle", 1) || Begins("version", 1) || Begins("outputformat", 1) || Begins("psconsolefile", 1)) i++;
            }
            return (null, null);
        }

        private static readonly string[] ParametersWithValue = ["executionpolicy", "ep", "inputformat", "if", "of", "configurationname", "configurationfile", "custompipename", "workingdirectory", "wd", "settingsfile", "encodedarguments", "ea"];

        /// <summary>PowerShell started with -EncodedCommand; a parameter with the same letters after -File belongs to the script.</summary>
        public static bool HasEncodedCommand(CommandFact c) => c.Is(PowerShellPrograms) && PowerShellArguments(c).Encoded is { Length: >= 8 };

        private static IEnumerable<EventJudgement> PowerShell(CommandFact c, int depth)
        {
            var (encoded, command) = PowerShellArguments(c);
            if (command is not null)
                foreach (var hit in Script(new ScriptFact(command), depth + 1, false)) yield return hit;
            if (encoded is not { Length: >= 8 }) yield break;
            var shown = EventFacts.Shown(c.Text);
            if (Decoded(encoded) is not { } text)
            {
                yield return new EventJudgement("PowerShell pornit cu o comandă codificată care nu se poate citi", "Medium", "T1059.001", "Comanda este dată în formă codificată, iar textul ei nu s-a putut decoda.",
                    "Codificarea singură nu este o dovadă de atac. Verificați cine a pornit comanda și scripturile înregistrate de PowerShell la aceeași oră.", "{who} a pornit PowerShell cu o comandă codificată, al cărei text nu se poate citi") { Item = shown };
                yield break;
            }
            var intro = $"Comanda este codificată (Base64); textul decodat: „{EventFacts.Shown(text)}”.";
            bool found = false;
            foreach (var hit in Script(new ScriptFact(text), depth + 1, true).Concat(Protections(unread => ProtectionCommands.InScript(text, unread: unread), text)))
            {
                found = true;
                yield return hit with { Item = shown, Seen = $"{intro} {hit.Seen}" };
            }
            if (!found)
                yield return new EventJudgement("PowerShell pornit cu o comandă codificată", "Low", "T1059.001", $"{intro} Niciuna dintre regulile aplicației nu se potrivește cu acest text; citiți-l.",
                    "Și programele de administrare trimit comenzi codificate (de exemplu Ansible); codificarea singură nu este o dovadă de atac.", "{who} a pornit PowerShell cu o comandă codificată") { Item = shown };
        }

        /// <summary>The text of -EncodedCommand (Base64 of UTF-16); a value cut at its end is read as far as it goes. Null when it is not text.</summary>
        internal static string? Decoded(string value)
        {
            int n = 0;
            while (n < value.Length && (char.IsAsciiLetterOrDigit(value[n]) || value[n] is '+' or '/')) n++;
            if (n % 4 == 1) n--;
            var bytes = Convert.FromBase64String(value[..n].PadRight((n + 3) / 4 * 4, '='));
            var text = Encoding.Unicode.GetString(bytes, 0, bytes.Length / 2 * 2);
            return text.Length >= 3 && text.Count(ch => ch is '\t' or '\r' or '\n' || ch is >= ' ' and < '\u0250' || ch is >= '\u2010' and <= '\u2026') >= text.Length * 0.9 ? text : null;
        }

        // text that comes over the network into the script, and what runs a text
        private static readonly Regex FromNetwork = new(@"\b(?:DownloadString|DownloadData|OpenRead|GetStringAsync|Invoke-WebRequest|Invoke-RestMethod|iwr|irm|curl|wget)\b|\bXMLHTTP\b|\.GetStream\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // a download that is kept as a file (-OutFile) and not passed on (-PassThru): what the script runs next is the file, not the text
        private static readonly Regex SavesFile = new(@"\s-(?:OutF\w*|o|-output|-remote-name)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PassesOn = new(@"\s-Pass", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // ; | or the end of a line; a line that ends in ` goes on
        private static readonly Regex StatementEnd = new(@"[;|]|(?<!`)\r|(?<!`\r?)\n", RegexOptions.CultureInvariant);
        private static readonly Regex FromBase64 = new(@"FromBase64String\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RunsText = new(@"\b(?:iex|Invoke-Expression)\b|\.InvokeScript\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RunsBlock = new(@"\[(?:System\.Management\.Automation\.)?scriptblock\]\s*::\s*Create\s*\(|\bAssembly\]\s*::\s*Load\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // the file is one word or one text in quotation marks, and its name ends with the extension: „app.js.map” is no script
        private static readonly Regex DownloadedProgram = new(@"\bDownloadFile\s*\([^)]{0,400}?\.(?:exe|dll|scr|ps1|bat|cmd|vbs|js|hta)(?![\w.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Downloads = new(@"\b(?:Invoke-WebRequest|iwr|wget|curl|Start-BitsTransfer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SavesProgram = new(@"\s-(?:OutFile|Destination)\s+(?:""[^""\r\n]{0,300}|'[^'\r\n]{0,300}|[^\s""']{0,300})\.(?:exe|dll|scr|ps1|bat|cmd|vbs|js|hta)(?![\w.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // AMSI is what lets the antivirus see a script before it runs
        private static readonly Regex AmsiField = new(@"AmsiUtils|amsiInitFailed|amsiContext|amsiSession", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Reflection = new(@"\bGetField\s*\(|\bSetValue\s*\(|\.GetMethod\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AmsiFunction = new(@"AmsiScan(?:Buffer|String)|AmsiOpenSession", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MemoryAllocate = new(@"\b(?:(?:Nt|Zw)?(?:AllocateVirtualMemory|ProtectVirtualMemory)|VirtualAlloc(?:Ex)?|VirtualProtect(?:Ex)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MemoryWrite = new(@"\b(?:WriteProcessMemory|(?:Nt|Zw)WriteVirtualMemory|RtlMoveMemory|RtlCopyMemory|Marshal\]\s*::\s*Copy)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MemoryRun = new(@"\b(?:Create(?:Remote)?Thread(?:Ex)?|NtCreateThreadEx|RtlCreateUserThread|QueueUserAPC|SetThreadContext|GetDelegateForFunctionPointer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // every shadow copy, not one chosen by its number
        private static readonly Regex ShadowObjects = new(@"Win32_ShadowCopy\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DeletesObject = new(@"\.\s*Delete\s*\(|\bRemove-(?:CimInstance|WmiObject)\b|\brwmi\b|\brcim\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ChoosesOne = new(@"\bWhere(?:-Object)?\b|\|\s*\?\s*\{|\s-Filter\b|\bShadowID\b|\.ID\b|-MethodName\s+Create\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // not written as one word: this application holds no command that clears a log, not even as a text (ReadOnlyCollectionTests)
        private static readonly Regex LogClearStatement = new(@"^(?:Clear|Remove)-EventLog\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LogClearCall = new(@"\bEventLogSession\]?[^\r\n;]{0,80}\.ClearLog\s*\(\s*[""']?(?<log>[^""')]*)|\bGet-EventLog\b[^;]{0,200}\.\s*Clear\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MailRule = new(@"^(?:New|Set)-InboxRule\b.*\s-(?:ForwardTo|ForwardAsAttachmentTo|RedirectTo)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        private static readonly Regex MailForward = new(@"^Set-Mailbox\b.*\s-Forwarding(?:Smtp)?Address\s+(?!\$null)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        private static readonly Regex AttackCommand = new(@"^Invoke-(?<tool>Mimikatz|Inveigh)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BrowserStore = new(@"(?:User Data|Firefox\\+Profiles)\b[^""'\r\n]{0,120}\b(?:Login Data|logins\.json|key4\.db)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Unprotects = new(@"\bProtectedData\]?\s*::\s*Unprotect\b|\bCryptUnprotectData\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <param name="hidden">The text came from an encoded command: running another text from it is then one more layer of hiding.</param>
        private static IEnumerable<EventJudgement> Script(ScriptFact s, int depth, bool hidden)
        {
            if (depth > 4) yield break;
            var code = s.Acting;
            if (code.Length == 0) yield break;

            EventJudgement Hit(int at, string severity, string technique, string title, string what, string caution, string plain) => new(title, severity, technique, what, caution, plain) { Item = Around(s.Code, at) };

            if (Near(code, TextFromNetwork(code), RunsText, RunsBlock) is { } run)
                yield return Hit(run, "High", "T1059.001", "Script PowerShell care execută direct un text adus din rețea", "Scriptul aduce un text prin rețea și îl execută fără să îl salveze ca fișier.",
                    "Așa se instalează și unele programe cunoscute (de exemplu Chocolatey), dar și multe programe rele. Textul adus nu apare aici: verificați adresa și scripturile înregistrate imediat după acesta.",
                    "{who} a pornit PowerShell cu o comandă care aduce un text din rețea și îl execută imediat");
            else if (Near(code, FromBase64.Matches(code), RunsText) is { } hiddenText)
                yield return Hit(hiddenText, "High", "T1059.001", "Script PowerShell care execută un text ascuns în Base64", "Scriptul decodifică un text și îl execută imediat.",
                    "Ascunderea textului nu spune ce face el. Verificați scriptul înregistrat imediat după acesta: acolo apare textul decodat.", "{who} a pornit PowerShell cu o comandă care decodifică un text ascuns și îl execută");
            else if (Near(code, FromBase64.Matches(code), RunsBlock) is { } library)
                yield return Hit(library, "Medium", "T1059.001", "Script PowerShell care încarcă un program sau un script din Base64", "Scriptul decodifică un text și îl încarcă în memorie, fără să îl salveze ca fișier.",
                    "O fac și unelte de administrare (de exemplu Ansible). Verificați de unde vine scriptul.", "{who} a pornit PowerShell cu un script care încarcă în memorie un text codificat");
            else if (hidden && RunsText.Match(code) is { Success: true } again)
                yield return Hit(again.Index, "High", "T1059.001", "Comandă PowerShell codificată care execută un alt text", "Textul decodat pornește, la rândul lui, un alt text ca pe o comandă (Invoke-Expression).",
                    "Dubla ascundere se folosește rar în administrarea obișnuită. Verificați cine a pornit comanda și scripturile înregistrate la aceeași oră.", "{who} a pornit PowerShell cu o comandă codificată, care execută la rândul ei un alt text");
            if (ProgramFromNetwork(code) is { } saved)
                yield return Hit(saved, "Medium", "T1105", "Program sau script adus din rețea, din linia de comandă", "Scriptul aduce prin rețea un fișier care se poate executa.",
                    "Așa se aduc și programele cinstite. Verificați adresa, cine a dat comanda și ce este fișierul.", "{who} a dat o comandă care aduce din rețea un program sau un script");
            if (AmsiField.Match(code) is { Success: true } field && Reflection.IsMatch(code) || AmsiFunction.Match(code) is { Success: true } && (MemoryAllocate.IsMatch(code) || MemoryWrite.IsMatch(code)))
                yield return Hit((AmsiField.Match(code) is { Success: true } f ? f : AmsiFunction.Match(code)).Index, "High", "T1562.001", "Script PowerShell care încearcă să oprească verificarea antivirus a scripturilor",
                    "Scriptul schimbă din interior AMSI, partea prin care antivirusul vede scripturile înainte să ruleze.", "O fac și testele de securitate autorizate. Evenimentul nu arată dacă schimbarea a reușit: verificați cine a rulat scriptul și ce a rulat după el.",
                    "{who} a rulat un script care încearcă să oprească verificarea antivirus a scripturilor");
            if (MemoryAllocate.IsMatch(code) && MemoryWrite.IsMatch(code) && MemoryRun.Match(code) is { Success: true } start)
                yield return Hit(start.Index, "High", "T1055", "Script PowerShell care scrie cod în memorie și îl pornește", "Scriptul folosește împreună funcțiile Windows care rezervă memorie, scriu în ea și pornesc ce s-a scris.",
                    "Programele obișnuite de administrare nu au nevoie de aceste funcții; unele unelte de diagnosticare, da. Verificați de unde vine scriptul.", "{who} a rulat un script care pune un program direct în memorie și îl pornește, fără fișier pe disc");
            if (DeletesAllShadows(code) is { } shadows)
                yield return Hit(shadows, "High", "T1490", "Script PowerShell care șterge copiile de umbră", "Scriptul șterge copiile de umbră (copiile de siguranță făcute de Windows), fără să aleagă una anume.", BackupCaution, DeletedBackups);
            if (BrowserStore.Match(code) is { Success: true } passwords && Unprotects.IsMatch(code))
                yield return Hit(passwords.Index, "High", "T1555.003", "Script PowerShell care citește parolele salvate în browser", "Scriptul numește fișierul în care browserul ține parolele și folosește funcția Windows care le decriptează.",
                    "O fac și uneltele de mutare a profilului sau de recuperare a parolelor. Verificați cine a rulat scriptul.", "{who} a rulat un script care citește parolele salvate în browser");
            if (LogClearCall.Match(code) is { Success: true } call)
                yield return TypedLogClear(call.Groups["log"].Value, Around(s.Code, call.Index));

            foreach (var statement in s.Starts())
            {
                if (LogClearStatement.IsMatch(statement))
                    yield return TypedLogClear(LogOfStatement(new CommandFact(statement)), EventFacts.Shown(statement));
                else if (MailRule.IsMatch(statement) || MailForward.IsMatch(statement))
                    yield return new EventJudgement("Regulă de redirecționare a e-mailului, făcută din PowerShell", "Medium", "T1114.003", "Comanda trimite mai departe, automat, mesajele unei căsuțe.",
                        "Aplicația nu știe dacă destinația este autorizată: întrebați titularul căsuței și administratorul de e-mail.", "{who} a dat comanda pentru o regulă care trimite automat mai departe e-mailurile unei căsuțe") { Item = EventFacts.Shown(statement) };
                else if (AttackCommand.Match(statement) is { Success: true } attack)
                    yield return attack.Groups["tool"].Value.StartsWith("M", StringComparison.OrdinalIgnoreCase)
                        ? new EventJudgement("Comandă pentru citirea parolelor din memorie", "High", "T1003.001", "Scriptul pornește comanda cu numele unei unelte făcute pentru citirea parolelor din memoria Windows.",
                              "Evenimentul nu arată dacă parolele au fost citite: verificați cine a rulat scriptul.", "{who} a dat o comandă pentru citirea parolelor din memorie") { Item = EventFacts.Shown(statement) }
                        : new EventJudgement("Program cu numele unei unelte de capturat autentificări în rețea", "High", "T1557.001", "Scriptul pornește comanda cu numele unei unelte care răspunde în locul altor calculatoare, ca să primească autentificările lor.",
                              "Aplicația nu a observat trafic de rețea. Verificați cine a rulat scriptul.", "{who} a pornit un program cu numele unei unelte de capturat autentificări din rețea") { Item = EventFacts.Shown(statement) };
            }
            foreach (var command in s.Commands(KnownPrograms))
                foreach (var hit in Command(command, depth + 1)) yield return hit;
        }

        /// <summary>
        /// The words that bring a text over the network, without the downloads that are only kept as a file. Each statement is read once, however many such words it has: the script is
        /// written by whoever runs it, and the live alerts judge it between two refreshes of the window.
        /// </summary>
        private static IEnumerable<Match> TextFromNetwork(string code)
        {
            int end = -1, kept = -1, passed = -1;
            foreach (Match word in FromNetwork.Matches(code))
            {
                if (word.Index >= end)
                {
                    end = EndOfStatement(code, word.Index);
                    var statement = code[word.Index..end];
                    kept = word.Index + (SavesFile.Matches(statement) is { Count: > 0 } saves ? saves[^1].Index : -1);
                    passed = word.Index + (PassesOn.Matches(statement) is { Count: > 0 } passes ? passes[^1].Index : -1);
                }
                if (kept < word.Index || passed > word.Index) yield return word;
            }
        }

        /// <summary>Where the script brings a file that can be run, by the name it is saved under.</summary>
        private static int? ProgramFromNetwork(string code)
        {
            if (DownloadedProgram.Match(code) is { Success: true } file) return file.Index;
            int end = -1;
            foreach (Match word in Downloads.Matches(code))
            {
                if (word.Index < end) continue;   // its statement was read from the first such word on
                end = EndOfStatement(code, word.Index);
                if (SavesProgram.IsMatch(code[word.Index..end])) return word.Index;
            }
            return null;
        }

        private static int EndOfStatement(string code, int from) => StatementEnd.Match(code, from) is { Success: true } m ? m.Index : code.Length;

        /// <summary>Where one of the <paramref name="actions"/> stands within 600 characters of one of the <paramref name="sources"/>: far apart in a long script the two have nothing to do with each other.</summary>
        private static int? Near(string code, IEnumerable<Match> sources, params Regex[] actions)
        {
            var from = sources.ToList();
            if (from.Count == 0) return null;
            foreach (var action in actions)
            {
                int i = 0;   // both lists are in the order of the text: one pass is enough
                foreach (Match a in action.Matches(code))
                {
                    while (i < from.Count && from[i].Index < a.Index - 600) i++;
                    if (i < from.Count && from[i].Index <= a.Index + 600) return Math.Min(a.Index, from[i].Index);
                }
            }
            return null;
        }

        /// <summary>Win32_ShadowCopy objects that are deleted without being chosen by their number: a backup program, and this application's collection, delete only the copy they made.</summary>
        private static int? DeletesAllShadows(string code)
        {
            foreach (Match m in ShadowObjects.Matches(code))
            {
                var after = code.AsSpan(m.Index, Math.Min(300, code.Length - m.Index)).ToString();
                if (DeletesObject.Match(after) is { Success: true } d && !ChoosesOne.IsMatch(after[..d.Index]) && !ChoosesOne.IsMatch(code[Math.Max(0, m.Index - 80)..m.Index])) return m.Index;
            }
            return null;
        }

        private static string Around(string code, int at)
        {
            int from = Math.Max(0, at - 40);
            return (from > 0 ? "…" : "") + EventFacts.ShownFrom(code, from, 240);
        }

        private static string? LogOfStatement(CommandFact c)
        {
            for (int i = 0; i < c.Args.Count; i++)
                if (c.Args[i].StartsWith("-l", StringComparison.OrdinalIgnoreCase)) return i + 1 < c.Args.Count ? c.Args[i + 1] : null;
            return c.Args.FirstOrDefault(a => !a.StartsWith('-'));
        }

        // ================================================================ cleared logs

        private const string UnnamedLog = "jurnal nenumit în eveniment";

        /// <summary>1102 and 104 of the event log service: the same numbers mean something else for other providers.</summary>
        public static bool IsLogClear(ParsedEvent e) =>
            e.EventId is 1102 or 104 && (EventFacts.From(e, "Eventlog") || e.EventId == 1102 && string.Equals(e.ProviderName, "Security", StringComparison.OrdinalIgnoreCase)
                                         || e.XmlData?.Contains("<LogFileCleared", StringComparison.Ordinal) == true);

        private static LogClearAssessmentItem Assess(ParsedEvent e, string channel, LogMaintenancePolicy? policy)
        {
            var (user, domain) = LogClearAssessment.SubjectFromXml(e.XmlData);
            return LogClearAssessment.AssessUnscheduled(channel, new DateTimeOffset(e.TimeCreated.ToUniversalTime()), policy, user, domain);
        }

        /// <summary>The log that a 1102 or a 104 says was cleared, for the alert and for the line of the event in the lists; "" when the event does not name it.</summary>
        public static string ClearedLog(ParsedEvent e) =>
            LogClearAssessment.ClearedChannel(e.EventId, e.XmlData) is { Length: > 0 } named ? named
                : EventFacts.Field(e, "Channel") ?? (ClearedLogText.Match(e.Message ?? "") is { Success: true } said ? said.Groups[1].Value : "");

        private static readonly Regex ClearedLogText = new(@"^\s*The (.{1,120}?) log file was cleared", RegexOptions.CultureInvariant);

        private static EventJudgement OfLogClear(ParsedEvent e, LogMaintenancePolicy? policy)
        {
            var named = EventFacts.Shown(ClearedLog(e), 120);
            var channel = named.Length > 0 ? named : UnnamedLog;
            var clear = Assess(e, channel, policy);
            return new EventJudgement($"Jurnal de evenimente golit ({(clear.Lifecycle == LogClearLifecycle.Routine ? "planificat" : "necesită verificare")})", clear.Severity.ToString(), "T1070.001",
                $"{On(e)}: golire de jurnal ({channel}) (EID {e.EventId}){By(e)}.", $"Golirea poate fi mentenanță planificată sau ascundere de urme după compromitere; {clear.Reason}",
                named.Length > 0 ? $"{{who}} a șters jurnalul „{named}” (lista cu ce s-a făcut pe calculator)" : "{who} a șters jurnalul de evenimente (evenimentul nu arată care anume)") { Item = channel };
        }

        /// <summary>The name of a log as typed; "" for „$_” or „%1”, a name only the script knows.</summary>
        private static string LogName(string? log) => log?.Trim('"', '\'', ' ') is { Length: > 0 } n && n[0] is not ('$' or '%' or '(') ? EventFacts.Shown(n, 120) : "";

        private static EventJudgement TypedLogClear(string? log, string shown)
        {
            var name = LogName(log);
            return new EventJudgement("Comandă de golire a unui jurnal de evenimente (necesită verificare)", "Medium", "T1070.001", $"Comanda cere golirea {(name.Length > 0 ? $"jurnalului „{name}”" : "unui jurnal")}.",
                LogClearCaution, $"{{who}} a dat comanda de golire a {(name.Length > 0 ? $"jurnalului „{name}”" : "unui jurnal")}") { Item = shown };
        }

        /// <summary>A typed clear is judged like a finished one: by an approved account in its maintenance window it is routine.</summary>
        private static EventJudgement Planned(EventJudgement hit, ParsedEvent e, LogMaintenancePolicy? policy)
        {
            if (policy is null) return hit;
            var clear = Assess(e, UnnamedLog, policy);
            return hit with
            {
                Title = clear.Lifecycle == LogClearLifecycle.Routine ? "Comandă de golire a unui jurnal de evenimente (planificată)" : hit.Title, Severity = clear.Severity.ToString(),
                Caution = $"După profilul de procedură, golirea este {LogClearAssessment.LifecycleText(clear.Lifecycle)}. Rezultatul ei nu se vede în acest eveniment.",
            };
        }

        // ================================================================ the audit policy

        internal const string PolicyChangeTitle = "Auditarea Windows schimbată (politica de audit)";
        internal const string PolicyChangeSteps = "Aflați cine a cerut schimbarea și comparați politica de audit cu cea aprobată pentru stație; dacă nu este justificată, readuceți politica aprobată.";

        /// <summary>One change of the audit policy (Security 4719), read in one place for the alerts and for „Conturi locale și USB”: the same event has the same severity in both.</summary>
        internal sealed record PolicyChange(ParsedEvent Event, string Actor, bool ByWindows, bool Removes, string Subcategory, LogClearAssessmentItem Assessed)
        {
            public string Technique => Removes && Assessed.Severity >= LogAnalyzer.Dfir.Model.Severity.Medium ? "T1562.002" : "";

            /// <summary>What the procedure profile says about it.</summary>
            public string Profile => Assessed.Lifecycle switch
            {
                LogClearLifecycle.Routine => "După profilul de procedură, schimbarea este planificată: cont aprobat, în fereastra de mentenanță.",
                LogClearLifecycle.Unexpected => "Schimbarea nu se potrivește cu profilul de mentenanță.",
                _ => "Nu există profil de procedură care să arate dacă schimbarea a fost planificată.",
            };
        }

        internal static PolicyChange PolicyChangeOf(ParsedEvent e, LogMaintenancePolicy? policy)
        {
            var changes = EventFacts.Field(e, "AuditPolicyChanges", "Changes", "Audit Policy Change") ?? "";
            // %%8448 / %%8450: the recording of successes / failures was removed; the English message has the words instead
            bool removes = changes.Contains("%%8448", StringComparison.Ordinal) || changes.Contains("%%8450", StringComparison.Ordinal) || !EventFields.HasXml(e) && changes.Contains("removed", StringComparison.OrdinalIgnoreCase);
            var user = EventFacts.Field(e, "SubjectUserName", "Account Name", "Subject") ?? "";
            // an event kept only as text has the SID where the program that exported it did not put the name in its place
            var sid = EventFacts.Field(e, "SubjectUserSid") ?? (EventFacts.Field(e, "SubjectUserSid", "Security ID", "Subject") is { } written && AccountResolver.IsSid(written) ? written : "");
            var assessed = LogClearAssessment.AssessAuditPolicyChange(new AuditPolicyChangeEvent(new DateTimeOffset(EventTimeText.ToUtc(e.TimeCreated)), user,
                EventFacts.Field(e, "SubjectDomainName", "Account Domain", "Subject") ?? "", sid, removes ? "%%8448" : ""), policy);
            return new PolicyChange(e, EventFacts.Actor(e) ?? "", LogClearAssessment.MadeByWindows(user, sid), removes, SubcategoryName(EventFacts.Field(e, "SubcategoryGuid", "Subcategory GUID", "Audit Policy Change")), assessed);
        }

        private static string SubcategoryName(string? guid) => Guid.TryParse(guid?.Trim('{', '}'), out var id) ? AuditSubcategories.ByName.FirstOrDefault(p => p.Value == id).Key ?? "" : "";

        /// <summary>Switching the auditing off comes before what must not be seen. What Windows sets by itself (the group policy, at every refresh) is a row of the page, not an alert.</summary>
        private static EventJudgement? OfPolicyChange(ParsedEvent e, LogMaintenancePolicy? policy)
        {
            var change = PolicyChangeOf(e, policy);
            if (change.ByWindows && change.Assessed.Severity == LogAnalyzer.Dfir.Model.Severity.Info) return null;
            var category = change.Subcategory.Length > 0 ? $" (categoria, cu numele din Windows: {change.Subcategory})" : "";
            return new EventJudgement(PolicyChangeTitle, change.Assessed.Severity.ToString(), change.Technique,
                $"{On(e)} politica de audit a fost schimbată{By(e)} (Security 4719): {(change.Removes ? "a fost oprită înregistrarea unor evenimente" : "schimbarea nu oprește înregistrarea vreunei categorii de evenimente")}{category}.",
                change.Assessed.Lifecycle == LogClearLifecycle.Routine ? change.Profile : $"{change.Profile} {PolicyChangeSteps}",
                change.Removes ? $"{{who}} a oprit înregistrarea unor evenimente ale Windows{category}: ce s-a făcut după aceea poate lipsi din jurnal"
                    : $"{{who}} a schimbat ce fel de evenimente înregistrează Windows{category}, fără să oprească vreo categorie") { Item = change.Actor.Length > 0 ? EventFacts.Shown(change.Actor, 120) : "cont nenumit în eveniment" };   // not the category: one command writes an event for each of the 59
        }

        // ================================================================ services and drivers

        /// <summary>
        /// Drivers with a published weakness that lets any program reach the kernel, and the product each belongs to. The ones marked with true are unpacked in user
        /// folders by their own product too, so the folder says nothing about them.
        /// </summary>
        private static readonly Dictionary<string, (string Product, bool Portable)> AbusedDrivers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["rtcore64.sys"] = ("MSI Afterburner", false), ["rtcore32.sys"] = ("MSI Afterburner", false), ["dbutil_2_3.sys"] = ("actualizările BIOS Dell", true), ["gdrv.sys"] = ("utilitarele GIGABYTE", false),
            ["iqvw64e.sys"] = ("diagnosticul plăcilor de rețea Intel", true), ["capcom.sys"] = ("un joc Capcom", false), ["mhyprot2.sys"] = ("jocul Genshin Impact", false),
            ["asrdrv104.sys"] = ("utilitarele ASRock", false), ["winring0x64.sys"] = ("programe care arată temperatura componentelor", true), ["kprocesshacker.sys"] = ("Process Hacker", true),
            ["zam64.sys"] = ("Zemana AntiMalware", false), ["aswarpot.sys"] = ("Avast", false), ["truesight.sys"] = ("RogueKiller", true),
        };

        private static EventJudgement? AbusedDriver(string file)
        {
            if (!AbusedDrivers.TryGetValue(EventFacts.FileName(file), out var known)) return null;
            bool odd = !known.Portable && EventFacts.IsUserFolder(file);
            return new EventJudgement("Driver cu vulnerabilități cunoscute", odd ? "High" : "Medium", "T1068",
                $"Driverul „{EventFacts.FileName(file)}” ({known.Product}) are versiuni cu vulnerabilități publicate, prin care un program poate ajunge la drepturile nucleului Windows; versiunea lui nu se vede aici." +
                (odd ? " Fișierul stă într-un folder în care se poate scrie, de obicei, fără drepturi de administrator, nu în cel al produsului." : ""),
                $"Driverul ține de un produs cinstit; atacatorii îl aduc separat, ca să oprească antivirusul. Verificați dacă produsul ({known.Product}) este instalat și aprobat pe stație. Recunoașterea este după numele fișierului.",
                $"a fost încărcat un driver care are versiuni cu slăbiciuni cunoscute („{EventFacts.FileName(file)}”), folosite și de atacatori") { Item = EventFacts.Shown(file, 200) };
        }

        private static EventJudgement? OfDriver(ParsedEvent e, string file) =>
            AbusedDriver(file) is { } hit ? hit with { Seen = $"{On(e)} Windows a încărcat driverul „{hit.Item}” (Sysmon 6). {hit.Seen}" } : null;

        private static readonly string[] Interpreters = ["cmd.exe", "powershell.exe", "pwsh.exe", "mshta.exe", "wscript.exe", "cscript.exe"];

        private static EventJudgement? OfService(ParsedEvent e, EventFacts.ServiceInstall s, bool ordinaryToo)
        {
            // 7045 never says who installed the service; its account is the one the service runs as
            bool installer = e.EventId == 4697;
            var file = EventFacts.Shown(s.File, 240);
            var hits = new List<EventJudgement>();
            EventJudgement Hit(string severity, string technique, string title, string what, string caution) => new(title, severity, technique, what, caution, "");

            if (AbusedDriver(s.Command.Image) is { } driver) hits.Add(driver);
            if (s.Name.Equals("PSEXESVC", StringComparison.OrdinalIgnoreCase) || s.Command.Is("psexesvc.exe"))
                hits.Add(Hit("Medium", "T1569.002", "Serviciul PsExec instalat: comenzi primite de la alt calculator", "Cu acest serviciu se rulează aici comenzi trimise de pe alt calculator.",
                    "PsExec este o unealtă Microsoft de administrare, folosită și de atacatori pentru a trece de la un calculator la altul. Verificați cine s-a conectat și ce comenzi s-au rulat."));
            if (!s.Command.Is("psexesvc.exe")) hits.AddRange(Command(s.Command, 0).Concat(Protections(unread => ProtectionCommands.InCommandLine(s.File, unread: unread), s.File, new(() => Shown(s.Command)))));   // a service that only calls itself PSEXESVC is still judged by what it starts
            if (s.Command.Is(Interpreters))
                hits.Add(Hit("Medium", "T1543.003", "Serviciu nou care pornește un interpretor de comenzi", $"Serviciul pornește {s.Command.Program}, nu un program de serviciu.",
                    "Unii administratori fac astfel de servicii pentru scripturi; la fel fac și uneltele de atac de la distanță. Verificați comanda și cine a cerut serviciul."));
            if (RunsFromShare(s.Command))
                hits.Add(Hit("Medium", "T1543.003", "Serviciu nou al cărui program stă într-un folder partajat din rețea", "Fișierul nu este pe un disc al stației, ci într-un folder partajat.",
                    "Așa pornesc programe unele unelte de administrare de la distanță, dar și unele unelte de atac. Verificați calculatorul numit în cale, fișierul și cine a cerut serviciul."));
            if (EventFacts.IsUserFolder(s.Command.Image))
                hits.Add(Hit("Medium", "T1543.003", s.IsDriver ? "Driver nou al cărui fișier stă într-un folder în care pot scrie utilizatorii" : "Serviciu nou al cărui program stă într-un folder în care pot scrie utilizatorii", "Fișierul stă într-un folder în care se poate scrie, de obicei, fără drepturi de administrator.",
                    "Unele programe cinstite își pun acolo serviciul sau driverul. Verificați semnătura fișierului și cine a instalat programul."));
            if (ordinaryToo && hits.Count == 0)
                hits.Add(Hit("Low", "T1543.003", s.IsDriver ? "Driver nou instalat în Windows" : "Serviciu nou instalat în Windows", "",
                    s.Unread ? "Fișierul nu a putut fi judecat: citiți calea lui în textul evenimentului și verificați unde stă și cine a cerut instalarea."
                        : "Programele instalate, actualizările și driverele adaugă servicii în mod obișnuit; verificați numai ce nu recunoașteți."));
            if (Strongest(hits) is not { } hit) return null;

            var name = s.Name.Length > 0 ? $"{(s.IsDriver ? "driverul" : "serviciul")} „{EventFacts.Shown(s.Name, 120)}”" : s.IsDriver ? "un driver" : "un serviciu";
            return hit with
            {
                Seen = $"{On(e)} a fost instalat {name}{(installer ? By(e) : "")}{(file.Length > 0 ? $", cu fișierul „{file}”" : s.Unread ? "; mesajul evenimentului nu a putut fi citit în această limbă, deci fișierul lui nu apare aici" : "; calea fișierului lui lipsește din datele evenimentului")} ({s.Where}). {hit.Seen}".TrimEnd(),
                Plain = ServicePlain(e, s, installer) + (hit.Technique == "T1068" ? "; driverul are versiuni cu slăbiciuni cunoscute, folosite și de atacatori" : ""),
                Item = $"{(s.Name.Length > 0 ? EventFacts.Shown(s.Name, 120) : "fără nume")}{(file.Length > 0 ? $" ({file})" : "")}",
            };
        }

        // 7045: the account is the run-as account of the service, not who installed it: no one is credited
        private static string ServicePlain(ParsedEvent e, EventFacts.ServiceInstall s, bool installer)
        {
            var kind = s.IsDriver ? "driverul nou" : "serviciul nou";
            var what = s.Name.Length > 0 ? $"{kind} „{EventFacts.Shown(s.Name, 120)}”" : s.IsDriver ? "un driver nou" : "un serviciu nou";
            var text = installer ? $"{{who}} a instalat {what}" : $"A fost instalat {what}";
            if (s.File.Length == 0) return text;
            var start = EventFacts.Field(e, installer ? "ServiceStartType" : "StartType", "Service Start Type") ?? "";
            bool onDemand = start.StartsWith("demand", StringComparison.OrdinalIgnoreCase) || start.Equals("disabled", StringComparison.OrdinalIgnoreCase) || start is "3" or "4" or "0x3" or "0x4"
                            || start.Contains("la cerere", StringComparison.OrdinalIgnoreCase) || start.StartsWith("dezactivat", StringComparison.OrdinalIgnoreCase);
            return $"{text}, {(s.IsDriver ? "din fișierul" : onDemand ? "care folosește programul" : "care pornește singur programul")} {EventFacts.Shown(s.File, 240)}";
        }

        // ================================================================ rows of the tables brought by the triage collection

        /// <summary>A row this application made from a triage table: the state of the station when it was collected, without the time at which anything happened.</summary>
        private static EventJudgement? OfCollectedRow(ParsedEvent e)
        {
            string? Cell(string name) => EventFields.Xml(e.XmlData, name);
            return e.EventId switch
            {
                20101 => Cell("Record") is { } name ? DnsName(e, name.TrimEnd('.')) : null,
                20102 => (Cell("Path") ?? Cell("Name")) is { } driver ? ListedDriver(e, driver, Cell("IsSigned")) : null,
                20103 => Cell("Action") is { } action ? ListedTask(e, Cell("Name") ?? "fără nume", action, Cell("RunAs")) : null,
                20105 => ListedExclusion(e, Exclusion(Cell("Path")), Exclusion(Cell("Process"))),
                20107 => Cell("Path") is { } running && Strongest(Command(new CommandFact("", running), 0)) is { } known
                    ? known with { Seen = $"{On(e)} programul „{EventFacts.Shown(running, 200)}” era pornit la colectare. {known.Seen}", Item = EventFacts.Shown(running, 200) } : null,
                20109 => Cell("Command") is { } typed && JudgeScript(typed) is { } line
                    ? line with
                    {
                        Seen = $"{On(e)} istoricul PowerShell al contului „{EventFacts.Shown(Cell("User") ?? "nenumit", 120)}”, adus de colectare, conține comanda „{EventFacts.Shown(typed)}”. {line.Seen}",
                        Caution = $"{line.Caution} Istoricul nu arată când a fost dată comanda.", Item = EventFacts.Shown(typed),
                    } : null,
                _ => null,
            };
        }

        /// <summary>Services that lead to a computer whose address changes or that stands behind another network. Nothing else is read from the name of a site, not even its country.</summary>
        private static readonly string[] TunnelDomains =
            [".duckdns.org", ".no-ip.org", ".no-ip.biz", ".ddns.net", ".hopto.org", ".zapto.org", ".sytes.net", ".dynu.net", ".ngrok.io", ".ngrok.app", ".ngrok-free.app", ".ngrok.dev", ".trycloudflare.com",
             ".serveo.net", ".loca.lt", ".portmap.io", ".onion"];

        private static EventJudgement? DnsName(ParsedEvent e, string name) =>
            !TunnelDomains.Any(d => name.EndsWith(d, StringComparison.OrdinalIgnoreCase)) ? null
            : new("Nume al unui serviciu de tunel sau de DNS dinamic, în memoria DNS a stației", "Low", "",
                  $"{On(e)} memoria DNS avea la colectare numele „{EventFacts.Shown(name, 200)}”. Astfel de nume duc la calculatoare a căror adresă se schimbă sau care stau în spatele altei rețele.",
                  "Le folosesc și serverele de acasă, și mediile de test, dar și unele programe rele. Tabelul nu arată ce program a cerut numele și nici dacă s-a făcut o conexiune.",
                  "memoria DNS a stației conține numele unui calculator publicat printr-un serviciu de tunel sau de DNS dinamic") { Item = EventFacts.Shown(name, 200) };

        private static EventJudgement? ListedDriver(ParsedEvent e, string file, string? signed)
        {
            if (AbusedDriver(file) is { } abused) return abused with { Seen = $"{On(e)} lista driverelor adusă de colectare conține „{abused.Item}”. {abused.Seen}" };
            if (!string.Equals(signed, "False", StringComparison.OrdinalIgnoreCase)) return null;
            return new("Driver fără semnătură validă în lista adusă de colectare", "Medium", "", $"{On(e)} lista driverelor nu arată o semnătură validă pentru „{EventFacts.Shown(file, 200)}”.",
                "Lista arată la fel și un fișier care nu a putut fi citit, deci nu dovedește că driverul este nesemnat. Verificați pe stație semnătura fișierului și produsul de care ține.",
                "un driver al stației nu are o semnătură validă în lista adusă de colectare") { Item = EventFacts.Shown(file, 200) };
        }

        private static readonly string[] DeletingCommands = ["del.exe", "erase.exe", "rd.exe", "rmdir.exe"];
        private static readonly string[] CodeHosts = ["powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe"];
        private static readonly string[] CodeFiles = [".ps1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".dll"];

        /// <summary>
        /// What Windows starts by itself, from a scheduled task or a Run key: the command is judged as anywhere else, and so is the place of the file it runs. A program from the
        /// user's own folder is ordinary (OneDrive, Teams); a script or a library there, or anything started from where downloads land, has to be looked at.
        /// </summary>
        private static IEnumerable<EventJudgement> Autostart(CommandFact command, string technique, string caution)
        {
            foreach (var hit in Command(command, 0).Concat(Protections(unread => ProtectionCommands.InText(command.Text, unread), command.Text, new(() => Shown(command))))) yield return hit;
            foreach (var c in command.Nested().DefaultIfEmpty(command))
            {
                if (c.Is(DeletingCommands)) continue;   // a clean-up names the file it deletes
                var files = c.Args.Prepend(c.Image).Select(a => a.Split(',')[0]).ToList();   // rundll32 library.dll,Function
                if (files.FirstOrDefault(f => HasExtension(f, ProgramFiles) && IsLandingFolder(f)) is { } landed)
                    yield return new("Fișier pornit din Descărcări sau din folderul temporar", "Medium", technique,
                        $"Fișierul „{EventFacts.Shown(landed, 200)}” stă în folderul în care ajung fișierele descărcate sau dezarhivate.", caution, "");
                else if ((HasExtension(c.Image, CodeFiles) ? files : c.Is(CodeHosts) ? files.Skip(1) : []).FirstOrDefault(f => HasExtension(f, CodeFiles) && EventFacts.IsUserFolder(f)) is { } code)
                    yield return new("Script sau bibliotecă pornită dintr-un folder în care pot scrie utilizatorii", "Medium", technique,
                        $"Fișierul „{EventFacts.Shown(code, 200)}” stă într-un folder în care se poate scrie, de obicei, fără drepturi de administrator.", caution, "");
            }
        }

        /// <summary>A title after a lead-in: „PowerShell” keeps its capital.</summary>
        private static string Continued(string title) => title.Split(' ')[0].Skip(1).Any(char.IsUpper) ? title : char.ToLowerInvariant(title[0]) + title[1..];

        /// <summary>A value of a Run or RunOnce key: what Windows starts by itself when the user signs in.</summary>
        public static EventJudgement? JudgeRunValue(string key, string name, string command)
        {
            var start = new CommandFact(command);
            var hits = Autostart(start, "T1547.001", "Și programele cinstite pornesc așa. Verificați ce este fișierul, semnătura lui și cine l-a adus pe stație.").ToList();
            if (hits.Count == 0 && start.Nested().DefaultIfEmpty(start).Any(c => c.Is(Interpreters)))
                hits.Add(new("interpretor de comenzi pornit la deschiderea sesiunii", "Low", "T1547.001", "Valoarea pornește un interpretor de comenzi, nu un program obișnuit.",
                    "Așa se pornesc și scripturile instituției (de exemplu maparea unităților de rețea). Verificați ce face comanda și cine a adăugat-o.", ""));
            if (Strongest(hits) is not { } hit) return null;
            return hit with
            {
                Title = $"Pornire automată (cheia Run): {Continued(hit.Title)}",
                Seen = $"Valoarea „{EventFacts.Shown(name, 120)}” din [{EventFacts.Shown(key, 200)}] pornește „{Shown(start)}” la deschiderea sesiunii. {hit.Seen}",
                Plain = "", Item = $"{EventFacts.Shown(name, 120)}: {Shown(start)}",
            };
        }

        private static EventJudgement? ListedTask(ParsedEvent e, string task, string action, string? account)
        {
            // the actions of one task stand in one cell, separated by „; ”, which can also stand inside a command
            var commands = action.Split("; ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Prepend(action).Distinct().Select(a => new CommandFact(a));
            var hits = commands.SelectMany(c => Autostart(c, "T1053.005", "Unele programe de instalare își lasă astfel de activități pentru curățenie. Verificați ce este fișierul și cine a creat activitatea."));
            if (Strongest(hits) is not { } hit) return null;
            return hit with
            {
                Title = $"Activitate planificată: {Continued(hit.Title)}",
                Seen = $"{On(e)} activitatea planificată „{EventFacts.Shown(task, 120)}” pornește „{EventFacts.Shown(action)}”{(account is null ? "" : $", cu contul „{EventFacts.Shown(account, 120)}”")} (lista adusă de colectare). {hit.Seen}",
                Plain = "o activitate planificată a stației pornește o comandă care trebuie verificată", Item = $"{EventFacts.Shown(task, 120)}: {EventFacts.Shown(action, 200)}",
            };
        }

        private const string UnnamedList = "System.String[]";   // what Export-Csv writes in place of a list: there are exclusions, the table does not say which
        private static readonly Regex WholeDrive = new(@"^[A-Za-z]:\\?\*?$", RegexOptions.CultureInvariant);

        /// <summary>An excluded folder, file or program. The table of the antivirus status arrives as the same kind of row: its cells are True, False and dates, not exclusions.</summary>
        private static string? Exclusion(string? cell) =>
            cell is not null && (cell == UnnamedList || cell.Contains('\\') || cell.Contains('%') || cell.StartsWith('*') || WholeDrive.IsMatch(cell) || HasExtension(cell, ProgramFiles)) ? cell : null;

        private static EventJudgement? ListedExclusion(ParsedEvent e, string? place, string? program)
        {
            if (place is null && program is null) return null;
            var named = new[] { place is null or UnnamedList ? null : $"„{EventFacts.Shown(place, 200)}”", program is null or UnnamedList ? null : $"fișierele deschise de „{EventFacts.Shown(program, 200)}”" }.OfType<string>().ToList();
            var what = named.Count > 0 ? string.Join(" și ", named) : "cel puțin un folder sau un program (tabelul nu arată care)";
            bool wide = place is not null && (WholeDrive.IsMatch(place) || IsLandingFolder(place.TrimEnd('\\', '*') + @"\x")) || program is not null && Interpreters.Contains(EventFacts.FileName(program), StringComparer.OrdinalIgnoreCase);
            return new("Excludere din verificarea antivirus (Windows Defender)", wide ? "High" : "Medium", "T1562.001",
                $"{On(e)} Windows Defender nu verifică {what}, după tabelul adus de colectare.{(wide ? " Excluderea cuprinde un loc în care ajung fișierele aduse din afară sau un program care rulează scripturi." : "")}",
                "Unele programe cinstite cer excluderi (baze de date, copii de rezervă, programare); programele rele și le adaugă singure, ca să nu fie verificate. Aflați cine a cerut-o și de când există.",
                "antivirusul stației are o excludere: ce este acolo nu se verifică") { Item = named.Count > 0 ? what : "excludere fără nume în tabel" };
        }

        // ================================================================ one process in another

        private static EventJudgement? OfAccess(ParsedEvent e, EventFacts.ProcessAccess a)
        {
            if (!EventFacts.FileName(a.Target).Equals("lsass.exe", StringComparison.OrdinalIgnoreCase) || !a.ReadsMemory) return null;
            var source = EventFacts.FileName(a.Source);
            var folder = EventFacts.Folder(a.Source);
            // MiniDumpWriteDump leaves its library in the call trace; Windows Error Reporting copies the memory of any program that crashed
            bool dump = (a.CallTrace.Contains("dbgcore.dll", StringComparison.OrdinalIgnoreCase) || a.CallTrace.Contains("dbghelp.dll", StringComparison.OrdinalIgnoreCase))
                        && !(folder is @"\WINDOWS\SYSTEM32" or @"\WINDOWS\SYSWOW64" && source.StartsWith("WerFault", StringComparison.OrdinalIgnoreCase));
            (string Severity, string Title, string What)? hit =
                PasswordDumpers.Contains(source, StringComparer.OrdinalIgnoreCase) ? ("Critical", "Memoria procesului LSASS, deschisă de un program cu numele unei unelte de extras parole", "Numele programului este al unei unelte făcute pentru citirea parolelor.")
                : dump || source.StartsWith("procdump", StringComparison.OrdinalIgnoreCase) || source.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
                    ? ("High", "Memoria procesului LSASS, deschisă pentru copiere", dump ? "În urma apelului apare biblioteca Windows cu care se copiază memoria unui proces într-un fișier." : "Programul este unul cu care se copiază memoria unui proces într-un fișier.")
                // code that belongs to no file in the call trace of a program that is not installed where Windows and programs are
                : IsOutsideInstalled(a.Source) && a.CallTrace.Contains("UNKNOWN", StringComparison.OrdinalIgnoreCase)
                    ? ("High", "Memoria procesului LSASS, citită prin cod care nu ține de niciun fișier", "Programul nu stă în folderele Windows sau Program Files, iar în urma apelului apare cod care nu ține de niciun fișier de pe disc (UNKNOWN): așa arată codul pus direct în memorie.")
                : EventFacts.IsUserFolder(a.Source) ? ("Medium", "Memoria procesului LSASS, deschisă de un program dintr-un folder în care pot scrie utilizatorii", "Programul stă într-un folder în care se poate scrie, de obicei, fără drepturi de administrator. " + HonestReaders)
                : IsOutsideInstalled(a.Source) ? ("Medium", "Memoria procesului LSASS, citită de un program din afara folderelor Windows și Program Files (de verificat)", "Programul nu stă în folderele în care se instalează de obicei programele. " + HonestReaders)
                : null;
            if (hit is not { } h) return null;
            return new EventJudgement(h.Title, h.Severity, "T1003.001",
                $"{On(e)} programul „{EventFacts.Shown(a.Source, 200)}” a cerut accesul 0x{a.Mask:x} la lsass.exe, procesul care ține parolele; accesul cuprinde citirea memoriei ({a.Where}). {h.What}",
                "Evenimentul arată dreptul cerut, nu dacă parolele au fost citite. Unele programe de securitate și de diagnosticare cer același drept: verificați fișierul, semnătura lui și cine l-a pornit.",
                "{who} a deschis cu un program memoria în care Windows ține parolele; evenimentul nu arată dacă au fost citite") { Item = EventFacts.Shown(a.Source, 200) };
        }

        private const string HonestReaders = "O cer cinstit și unele unelte de diagnosticare pornite de un administrator (de exemplu Process Explorer) și unele programe de securitate sau de backup.";

        /// <summary>A file with a folder that is not under Windows, Program Files or Defender's own folder. Without a folder nothing is said about the place.</summary>
        private static bool IsOutsideInstalled(string path)
        {
            var folder = EventFacts.Folder(path);
            if (folder.Length == 0) return false;
            folder += "\\";
            if (folder.StartsWith(@"\PROGRAMDATA\MICROSOFT\WINDOWS DEFENDER\", StringComparison.Ordinal)) return false;
            return EventFacts.IsUserFolder(path)
                   || !(folder.StartsWith(@"\WINDOWS\", StringComparison.Ordinal) || folder.StartsWith(@"\PROGRAM FILES\", StringComparison.Ordinal) || folder.StartsWith(@"\PROGRAM FILES (X86)\", StringComparison.Ordinal));
        }

        /// <summary>Sysmon 8: a thread started in another program at an address outside its modules, by a program from a user folder.</summary>
        private static EventJudgement? OfRemoteThread(ParsedEvent e)
        {
            if (!EventFields.HasXml(e) || EventFacts.Field(e, "SourceImage") is not { } source || EventFacts.Field(e, "TargetImage") is not { } target) return null;
            // „-” = no module; an event without the field says nothing about it
            if (!e.XmlData!.Contains("StartModule", StringComparison.Ordinal) || EventFacts.Field(e, "StartModule") is not null || !EventFacts.IsUserFolder(source) || source.Equals(target, StringComparison.OrdinalIgnoreCase)) return null;
            return new EventJudgement("Cod pornit în alt program, din afara modulelor lui", "Medium", "T1055",
                $"{On(e)} programul „{EventFacts.Shown(source, 200)}” a pornit un fir de execuție în „{EventFacts.Shown(target, 200)}”, la o adresă care nu ține de niciun modul al acestuia (Sysmon 8).",
                "Așa lucrează codul pus direct în memoria altui program, dar și unele programe de depanare sau de protecție. Verificați fișierul din care a pornit și semnătura lui.",
                "{who} a pornit cu un program cod în memoria altui program") { Item = EventFacts.Shown(source, 200) };
        }

        // ================================================================ accounts and groups

        private static EventJudgement OfNewAccount(ParsedEvent e)
        {
            var account = EventFacts.Field(e, "TargetUserName", "Account Name", "New Account");
            var domain = EventFacts.Field(e, "TargetDomainName", "Account Domain", "New Account");
            // a local account carries the name of its computer, a domain account the name of the domain
            bool inDomain = domain is not null && !IsThisComputer(domain, e.MachineName);
            var name = account is null ? "un cont al cărui nume nu apare în eveniment" : $"contul „{EventFacts.Shown(EventFacts.Account(account, domain), 120)}”";
            return new EventJudgement("Cont de utilizator nou creat", "Medium", inDomain ? "T1136" : "T1136.001", $"{On(e)} a fost creat {name}{By(e)} (Security 4720).",
                "Crearea de conturi este și muncă obișnuită de administrare: verificați cererea pentru acest cont.", $"{{who}} a creat {(account is null ? "un cont nou" : $"contul nou „{EventFacts.Shown(account, 120)}”")}") { Item = account ?? "nenumit" };
        }

        /// <summary>Security 4740. In its XML the caller computer is written under TargetDomainName.</summary>
        private static EventJudgement OfLockout(ParsedEvent e)
        {
            var account = EventFacts.Field(e, "TargetUserName", "Account Name", "Account That Was Locked Out");
            var from = EventFacts.Field(e, "TargetDomainName", "Caller Computer Name", "Additional Information");
            var name = account is null ? "un cont al cărui nume nu apare în eveniment" : $"contul „{EventFacts.Shown(account, 120)}”";
            var caller = from is null ? "Evenimentul nu arată de pe ce calculator au venit încercările."
                : $"Calculatorul de pe care au venit încercările, după eveniment: „{EventFacts.Shown(from, 120)}”.";
            return new EventJudgement("Cont blocat de Windows", "Medium", "", $"{On(e)} {name} a fost blocat (Security 4740). {caller}",
                "Contul se blochează după prea multe parole greșite: poate titularul și-a uitat parola, un program o folosește pe cea veche sau cineva o ghicește. Întrebați titularul contului.",
                $"Windows a blocat {(account is null ? "un cont" : $"contul „{EventFacts.Shown(account, 120)}”")} după prea multe parole greșite") { Item = account ?? "nenumit" };
        }

        /// <summary>The name is this computer's own: a NetBIOS name has at most 15 characters, the event's computer name can be the full DNS name.</summary>
        internal static bool IsThisComputer(string name, string? machine)
        {
            var host = (machine ?? "").Split('.')[0];
            if (host.Length == 0) return true;   // nothing to compare with: not called a domain
            return name.Equals(host, StringComparison.OrdinalIgnoreCase) || host.Length > 15 && name.Equals(host[..15], StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Without a name the SID tells only whether the account is of a domain or of this computer; neither is guessed: a well-known domain group is named.</summary>
        internal static string MemberOf(EventFacts.GroupChange g, string? name) =>
            name is not null ? $"contul „{EventFacts.Shown(name, 120)}”"
            : Wp11Rules.DomainGroupOfSid(g.MemberSid) is { Length: > 0 } domainGroup ? $"grupul de domeniu „{domainGroup}”"
            : "un cont al cărui nume nu apare în eveniment";

        private static EventJudgement OfMembership(ParsedEvent e, EventFacts.GroupChange g)
        {
            var group = g.Group is null ? "într-un grup" : $"în grupul „{EventFacts.Shown(g.Group, 120)}”";
            var known = MemberOf(g, g.Member);
            var member = g.Member is null && g.MemberSid.Length > 0 ? $"{known} (SID {g.MemberSid})" : known;
            var (severity, title, rights) = g.IsAdministrators ? ("Medium", "Cont adăugat în grupul administratorilor", "Membrii acestui grup au drepturi depline pe calculator.")
                : g.IsDomainAdministrators ? ("Medium", "Cont adăugat într-un grup de administratori ai domeniului", "Membrii acestui grup au drepturi depline în domeniu.")
                : ("Low", "Cont adăugat într-un grup de securitate", "Nu este grupul administratorilor calculatorului și niciunul dintre grupurile de administratori ai domeniului (Domain Admins, Schema Admins, Enterprise Admins).");
            return new EventJudgement(title, severity, "T1098", $"{On(e)} {member} a fost adăugat {group}{(g.GroupSid.Length > 0 ? $" (SID {g.GroupSid})" : "")}{By(e)} (Security {e.EventId}). {(g.GroupSid.Length > 0 ? rights : "Evenimentul nu arată SID-ul grupului.")}",
                "Schimbările de grup sunt și muncă obișnuită de administrare: verificați cererea pentru această schimbare.", $"{{who}} a pus {known} {group}") { Item = $"{g.Member ?? (g.MemberSid.Length > 0 ? g.MemberSid : "cont nenumit")} → {g.Group ?? "grup nenumit"}" };
        }

        // ================================================================

        /// <summary>The tactic of a technique these rules write, in Romanian as in the case findings; "" for any other.</summary>
        public static string TacticOf(string technique) => RoLabels.Category(technique switch
        {
            "T1490" => "Impact",
            "T1105" => "Command and Control",
            "T1059" or "T1059.001" or "T1204.002" or "T1569.002" => "Execution",
            "T1218.005" or "T1218.010" or "T1055" or "T1562.001" or "T1562.002" or "T1562.004" or "T1070.001" or "T1027" or "T1036.005" => "Defense Evasion",
            "T1003.001" or "T1555.003" or "T1557.001" or "T1110.001" or "T1110.003" => "Credential Access",
            "T1033" => "Discovery",
            "T1136" or "T1136.001" or "T1098" or "T1543.003" or "T1053.005" or "T1547.001" => "Persistence",
            "T1068" or "T1134.001" => "Privilege Escalation",
            "T1114.003" => "Collection",
            _ => "",
        });
    }
}
