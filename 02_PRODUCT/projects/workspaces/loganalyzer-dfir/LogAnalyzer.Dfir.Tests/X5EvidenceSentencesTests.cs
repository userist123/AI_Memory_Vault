using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester P3 (wave 19): a finding says what its evidence shows, at the time of its own act, and names what stands beside it by number.</summary>
public sealed class X5EvidenceSentencesTests
{
    private const string Exe = @"C:\Users\user\AppData\Roaming\Sinc\sinc.exe", Volume = @"\VOLUME{01}\USERS\USER\APPDATA\ROAMING\SINC\SINC.EXE";
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");

    private static TimelineEvent Ran(double minute, string name = "SINC.EXE", string path = Volume, int count = 1) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "Prefetch", EvidenceId = "EV-PF-" + name, Locator = "pf" + minute, Process = name, Summary = "s",
        Fields = new Dictionary<string, string> { ["PrefetchHash"] = "A" + name, ["RunCount"] = count.ToString(), ["ReferencedFiles"] = path },
    };

    private static int _record = 500_000;

    private static TimelineEvent Started(double minute, string path = Exe, string user = "ana", string parent = @"E:\Situatie.pdf.exe") => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "EventLog:Security", EventId = "4688", Provider = "Microsoft-Windows-Security-Auditing", EvidenceId = "EV-1",
        Locator = $"EventRecordID={Interlocked.Increment(ref _record)}", Summary = "t", Path = path, Process = WinPath.GetFileName(path), User = user,
        Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["NewProcessName"] = path, ["SubjectUserName"] = user, ["CommandLine"] = "", ["NewProcessId"] = "0x10", ["ParentProcessName"] = parent },
    };

    private static TimelineEvent TaskCreated(double minute, string command = Exe, string user = "ana") =>
        Sec(4698, minute, ("TaskName", @"\Sincronizare"), ("SubjectUserName", user), ("TaskContent", $"<Task><Actions><Exec><Command>{command}</Command></Exec></Actions></Task>"));

    private static TimelineEvent TaskStored(string command = Exe) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(2), "", "test"), Source = "ScheduledTask", EvidenceId = "EV-XML", Locator = "Actions/Exec[1]", Summary = "t",
        Task = @"\Sincronizare", Path = command, Process = WinPath.GetFileName(command), Fields = new Dictionary<string, string> { ["Command"] = command, ["Arguments"] = "", ["ActionType"] = "Exec", ["Hidden"] = "true" },
    };

    private static Finding One(IEnumerable<Finding> all, string rule) => Assert.Single(all, f => f.RuleId == rule);

    /// <summary>P3-2: the program ran once, and the „2 alte constatări grave” were one task seen by two sources.</summary>
    [Fact]
    public void A_run_has_its_own_time_and_names_what_stands_beside_it_by_number_and_time()
    {
        using var zone = CaseClock.Use(Bucharest);
        var all = Correlation.Run([Ran(0), Started(0), TaskCreated(2), TaskStored()]);
        var task = One(all, "PERSIST-TASK");
        Assert.DoesNotContain(all, f => f.RuleId == "PERSIST-TASK-CONFIG");
        var run = One(all, "EXEC-USERPATH-CORRELATED");
        Assert.Equal(T0, run.FirstSeenUtc!.Value.UtcDateTime);
        Assert.Equal(T0, run.LastSeenUtc!.Value.UtcDateTime);
        Assert.Equal([task.FindingId], run.RelatedFindingIds);
        var made = CaseClock.Local(new DateTimeOffset(T0.AddMinutes(2), TimeSpan.Zero));
        Assert.Equal($"Programul „SINC.EXE” a rulat o dată dintr-un folder în care se poate scrie fără drepturi de administrator; la {made:HH:mm} a fost creată activitatea planificată care îl pornește ({task.FindingId})", run.PlainWhat);
        Assert.Contains($"Legături: {task.FindingId}, ", run.Description);
        Assert.EndsWith($" de constatarea {task.FindingId}.", run.ClassificationReason);
        Assert.Equal(["EV-1", "EV-PF-SINC.EXE"], run.SupportingEvidence.Select(r => r.EvidenceId).Order());
        Assert.Contains(task.Limitations, l => l.StartsWith($"Cu 2 minute înainte, sub același cont, a pornit programul „SINC.EXE” ({run.FindingId}): probele nu arată dacă", StringComparison.Ordinal));
    }

    [Fact]
    public void A_task_that_starts_another_program_is_named_and_a_program_that_ran_more_than_once_is_not_told_as_once()
    {
        using var zone = CaseClock.Use(Bucharest);
        var all = Correlation.Run([Ran(0, count: 4), Started(0), TaskCreated(2, @"C:\Users\user\AppData\Roaming\Alt\alt.exe", "ion")]);
        var run = One(all, "EXEC-USERPATH-CORRELATED");
        Assert.Contains("„SINC.EXE” a rulat dintr-un folder", run.PlainWhat);
        Assert.Contains("a fost creată activitatea planificată „Sincronizare” (", run.PlainWhat);
        Assert.DoesNotContain("care îl pornește", run.PlainWhat);
        Assert.DoesNotContain(One(all, "PERSIST-TASK").Limitations, l => l.Contains("a pornit programul", StringComparison.Ordinal));
    }

    /// <summary>With no record of the start, the finding claims what its one source shows (a run), so its strength does not depend on the evidence of others.</summary>
    [Fact]
    public void A_run_with_one_source_cites_only_itself_and_stays_a_run()
    {
        using var zone = CaseClock.Use(Bucharest);
        var all = Correlation.Run([Ran(0), TaskCreated(-1450), Ran(-1450, "MSIEXEC.EXE", @"\VOLUME{01}\WINDOWS\SYSTEM32\MSIEXEC.EXE|\VOLUME{01}\USERS\USER\APPDATA\ROAMING\SINC\X.CMD"), Ran(9, "MSHTA.EXE", @"\VOLUME{01}\WINDOWS\SYSTEM32\MSHTA.EXE|\VOLUME{01}\USERS\USER\APPDATA\ROAMING\SINC\Y.JS")]);
        var run = One(all, "EXEC-USERPATH-CORRELATED");
        Assert.Equal(SemanticType.Execution, run.SemanticType);
        Assert.Equal(["EV-PF-SINC.EXE"], run.SupportingEvidence.Select(r => r.EvidenceId));
        Assert.Equal(T0, run.FirstSeenUtc!.Value.UtcDateTime);
        var beside = One(all.Where(f => f.Process == "MSHTA.EXE"), "EXEC-SCRIPT-VIA-LOLBIN");
        Assert.EndsWith($" este altă constatare gravă ({beside.FindingId})", run.PlainWhat);
    }

    [Fact]
    public void A_chain_does_not_tell_twice_what_stands_beside_a_run()
    {
        using var zone = CaseClock.Use(Bucharest);
        var all = Correlation.Run([Ran(0), Started(0), TaskCreated(2), Ran(4, "MSHTA.EXE", @"\VOLUME{01}\WINDOWS\SYSTEM32\MSHTA.EXE|\VOLUME{01}\USERS\USER\APPDATA\ROAMING\SINC\Y.JS")]);
        var chain = One(all, "INCIDENT-CHAIN");
        Assert.DoesNotContain("a fost creată activitatea planificată care îl pornește", chain.PlainWhat);
        Assert.Contains("programul „SINC.EXE” a rulat o dată dintr-un folder", chain.PlainWhat);
    }

    // ---- P3-7: a shortcut and a recent files list name a file, they do not prove that somebody opened it ----

    private static TimelineEvent Trace(string source, double minute, string path, string user = "", params (string K, string V)[] f) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = source, EvidenceId = "EV-" + source, Locator = $"r{Interlocked.Increment(ref _record)}", Summary = "s", Path = path, User = user,
        Fields = f.ToDictionary(k => k.K, k => k.V, StringComparer.OrdinalIgnoreCase),
    };

    private static string Story(params TimelineEvent[] events) => Wp14Rules.FilesStory("S", "E", Wp14Rules.ActivityOn(events, "E"), events);

    [Fact]
    public void Traces_of_a_file_never_say_that_it_was_opened()
    {
        TimelineEvent lnk = Trace("LNK", 0, @"E:\Situatie.pdf.exe", "", ("DriveType", "REMOVABLE")), jump = Trace("JumpList", 0, @"E:\Situatie.pdf.exe"), read = Sec(4663, 1, ("ObjectName", @"E:\Plan.docx"), ("AccessMask", "0x1"), ("SubjectUserName", "ana"));
        Assert.Equal("urme din Windows (o scurtătură și lista de fișiere recente) trimit la fișierul „Situatie.pdf.exe” de pe stick; ele nu dovedesc singure că a fost deschis", Story(lnk, jump));
        Assert.Equal("o urmă din Windows (o scurtătură) trimite la fișierul „Situatie.pdf.exe” de pe stick; ea nu dovedește singură că a fost deschis", Story(lnk));
        // an audited read is an act of the account; the shortcut beside it stays a trace
        Assert.Equal("a accesat de pe stick fișierul „Plan.docx”; o urmă din Windows (o scurtătură) trimite la fișierul „Situatie.pdf.exe” de pe stick; ea nu dovedește singură că a fost deschis", Story(lnk, read));
        Assert.StartsWith("o urmă a contului „ana” (o scurtătură) trimite la", Story(Trace("LNK", 0, @"E:\a.txt", "ana", ("DriveType", "REMOVABLE"))));
        // the traces of the capability table that are told so are the ones that do not prove the opening
        foreach (var parser in new[] { "LnkParser", "JumpListParser" })
            Assert.Contains(ParserCapabilities.For(parser)!.CannotProve, c => c.Contains("deschis", StringComparison.Ordinal));
    }

    [Fact]
    public void After_a_connection_the_traces_are_told_apart_from_what_was_started_and_created()
    {
        AfterConnectItem Item(AfterConnectKind kind, string what, TimelineEvent e) => new(new DateTimeOffset(T0, TimeSpan.Zero), kind, what, "ana", 5, "s", e);
        AfterConnectWindow Window(params AfterConnectItem[] items) => new("S1", new DateTimeOffset(T0, TimeSpan.Zero), "ana", items, items.Length, 0);
        var lnk = Item(AfterConnectKind.FileTouched, @"E:\a.pdf", Trace("LNK", 0, @"E:\a.pdf"));
        var made = Item(AfterConnectKind.FileTouched, @"C:\Users\user\b.txt", Sysmon(11, 1, ("TargetFilename", @"C:\Users\user\b.txt")));
        var both = Wp14Rules.AfterConnectStory("S", [Window(lnk, made)]);
        Assert.StartsWith("a creat fișierul „b.txt” după ce a fost conectat stick-ul „S”", both);
        Assert.Contains("; o urmă din Windows (o scurtătură) trimite la fișierul „a.pdf”; ea nu dovedește singură că a fost deschis; legătura este doar în timp", both);
        var only = Wp14Rules.AfterConnectStory("S", [Window(lnk)]);
        Assert.StartsWith("După ce a fost conectat stick-ul „S”", only);
        Assert.DoesNotContain("a deschis", both + only);
        Assert.Equal(["urmă despre un fișier", "fișier creat"], new[] { lnk, made }.Select(i => i.KindText));
    }

    // ---- P3-12: a template sentence is printed only when the thing is missing from the finding ----

    private static List<Finding> Media(params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input());
    }

    private static TimelineEvent Stick(double minute, string serial, string semantics = "USB device last arrival (DEVPKEY 0066)") => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "USB", EvidenceId = "EV-USB", Locator = $"u{minute}", Summary = "x", TimeSemantics = semantics,
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["Serial"] = serial, ["DriveLetter"] = "E:", ["FriendlyName"] = "Demo Stick" },
    };

    private static string All(Finding f)
    {
        var x = FindingContract.Enrich([f]).Single();
        return string.Join("\n", x.Limitations.Concat(x.MissingEvidence).Concat(x.RecommendedNextSteps));
    }

    [Fact]
    public void A_stick_whose_serial_is_known_is_asked_for_by_that_serial()
    {
        var known = All(One(Media(Stick(0, "PROBA9999")), "MEDIA-UNKNOWN"));
        Assert.Contains("în care să căutați seria PROBA9999.", known);
        Assert.Contains("Căutați seria PROBA9999 în evidența suporturilor ținută de unitate", known);
        Assert.DoesNotContain("seria suportului (din Partition", known);
        Assert.DoesNotContain("Fără serie", known);
        Assert.DoesNotContain("Recolectați sursele care conțin seria", known);
        // without a serial, the sentences are true and stay
        Assert.Contains("Fără serie, suportul nu poate fi identificat.", All(Assert.Single(Media(Stick(0, "")), f => f.RuleId == "MEDIA-UNKNOWN")));
    }

    [Fact]
    public void A_program_from_a_known_stick_asks_for_that_stick_and_the_sentence_says_where_it_ran_from()
    {
        var all = Media(Stick(0, "PROBA9999"), Started(5, @"E:\Situatie.pdf.exe"));
        var run = All(One(all, "EXEC-FROM-REMOVABLE"));
        Assert.Contains("stick-ul cu seria PROBA9999, de pe care a rulat programul.", run);
        Assert.DoesNotContain("Identificați suportul", run);
        // P3-11
        Assert.StartsWith("Fișierul „Situatie.pdf.exe” a rulat de pe unitatea E: (stick-ul „Demo Stick”). Numele se termină în „.pdf.exe”", One(all, "EXEC-DISGUISED-NAME").PlainWhat);
    }

    [Fact]
    public void The_parent_that_the_case_shows_is_named_and_one_that_it_does_not_show_is_asked_for()
    {
        Finding Of(string parent) => One(Correlation.Run([Ran(0), Started(0, parent: parent), TaskCreated(2)]), "EXEC-USERPATH-CORRELATED");
        var named = All(Of(@"E:\Situatie.pdf.exe"));
        Assert.Matches(@"Programul a fost pornit de „Situatie\.pdf\.exe” \(Security, înregistrarea \d+\): verificați acel fișier și ce a mai pornit\.", named);
        Assert.DoesNotContain("probele cazului nu îl arată", named);
        Assert.Contains("Programul a fost pornit din Explorer (Security, înregistrarea ", All(Of(@"C:\Windows\explorer.exe")));
        Assert.Contains("Căutați în jurnale (4688, Sysmon 1) procesul care a pornit programul: probele cazului nu îl arată.", All(Of("")));
    }

    private static TimelineEvent AnyDesk(double minute) => Trace("Artifact:AnyDeskConnectionTrace", minute, "", "", ("Tool Id", "anydesk"), ("Session Evidence", "da"), ("Direction", "Incoming"), ("Accepted", "da"), ("Remote Id", "123456789"), ("Session Type", "sesiune"));

    [Fact]
    public void A_session_in_the_case_is_not_denied_and_without_a_profile_the_id_is_not_absent_from_it()
    {
        var tool = Ran(0, "ANYDESK.EXE", @"\VOLUME{01}\PROGRAM FILES (X86)\ANYDESK\ANYDESK.EXE");
        const string Denies = "Execuția uneltei nu arată o sesiune";
        var with = One(Run([tool, AnyDesk(3)]), "REMOTE-TOOL-EXECUTED");
        Assert.DoesNotContain(Denies, All(with));
        Assert.DoesNotContain("Cereți jurnalele uneltei", All(with));
        Assert.Contains(Denies, All(One(Run([tool]), "REMOTE-TOOL-EXECUTED")));
        // P3-21
        Assert.Contains("Sesiuni în jurnalul propriu al uneltei: 1, din care una de intrare acceptată; nu există un profil cu care să fie comparat ID-ul", with.Description);
        Assert.DoesNotContain("care nu este în profil", with.Description);
        Assert.Contains("din care una de intrare acceptată de la un ID/IP care nu este în profil", One(Run([tool, AnyDesk(3)], ProfileWithSoftware()), "REMOTE-TOOL-EXECUTED").Description);
        Assert.Equal("Că utilizatorul a deschis documentul.", ParserCapabilities.For("JumpListParser")!.CannotProve[0]);
    }

    // ---- P3-15: the second proof of a task is a proof ----

    [Fact]
    public void The_stored_definition_of_a_task_confirms_it_among_the_details_and_the_sentence_says_that_it_is_hidden()
    {
        var task = One(Correlation.Run([TaskCreated(0), TaskStored()]), "PERSIST-TASK");
        Assert.StartsWith("a creat în Windows activitatea planificată „Sincronizare” (ascunsă), care rulează singură", task.PlainWhat);
        Assert.Matches(@" Definiția stocată \(XML sau cache-ul din registru\) \(EV-XML\) confirmă, cu ora [^:]+:[^:]+: există pe calculator activitatea planificată „Sincronizare” \(ascunsă\), care pornește singură programul „sinc\.exe”", task.Description);
        Assert.DoesNotContain(task.Limitations, l => l.Contains("sinc.exe” (", StringComparison.Ordinal) || l.StartsWith("Ce spune", StringComparison.Ordinal));
        Assert.DoesNotContain("programată", string.Join(" ", task.Limitations) + task.PlainWhat + task.Description);
    }

    /// <summary>A copy with other words keeps every member, also one added later.</summary>
    [Fact]
    public void A_finding_with_other_words_keeps_everything_else()
    {
        var f = One(Correlation.Run([Ran(0), Started(0), TaskCreated(2)]), "EXEC-USERPATH-CORRELATED");
        FindingContract.Enrich([f]);
        var copy = FindingCopy.With(f, "Alt text", "altă descriere", "alt motiv");
        Assert.Equal(("Alt text", "altă descriere", "alt motiv"), (copy.PlainWhat, copy.Description, copy.ClassificationReason));
        foreach (var p in typeof(Finding).GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.Name is not ("PlainWhat" or "Description" or "ClassificationReason")))
            Assert.Equal(p.GetValue(f), p.GetValue(copy));
        Assert.NotEqual("Alt text", f.PlainWhat);
    }

    // ---- P3-19: the time belongs to what is told ----

    [Fact]
    public void A_run_key_has_the_time_at_which_the_key_was_written()
    {
        TimelineEvent Key(Timestamp at) => new()
        {
            Time = at, Source = "RunKey", EvidenceId = "EV-NT", Locator = "Run", Summary = "r", Path = Exe, Process = "sinc.exe",
            Fields = new(StringComparer.OrdinalIgnoreCase) { ["Hive"] = "NTUSER", ["Key"] = "Run", ["ValueName"] = "Sinc", ["Command"] = Exe },
        };
        string Tell(Timestamp at) => PlainStory.Tell(One(Correlation.Run([Key(at)]), "PERSIST-RUNKEY-USERPATH"), null, Bucharest);
        Assert.StartsWith("Pe 1 octombrie 2026, la ora 13:00, a fost scrisă ultima dată cheia din registru în care programul „sinc.exe” este pus să pornească singur la fiecare autentificare", Tell(Timestamp.FromUtc(T0, "", "test")));
        Assert.StartsWith("Programul „sinc.exe” este pus să pornească singur la fiecare autentificare", Tell(new Timestamp(null, "", "test")));
    }

    [Fact]
    public void What_followed_a_connection_is_counted_in_facts_with_the_records_beside()
    {
        var after = One(Media(Stick(0, "PROBA9999"), Started(5, @"E:\tool.exe"), Ran(5.2, "TOOL.EXE", @"\VOLUME{02}\TOOL.EXE"), Started(30, @"E:\alt.exe")), "MEDIA-AFTER-CONNECT");
        Assert.EndsWith(": 2 fapte asociate în timp (3 înregistrări)", after.Title);
    }

    /// <summary>P3-1, second half: „același cont” is not said of commands whose record shows no account.</summary>
    [Fact]
    public void Commands_without_an_account_are_not_gathered_as_those_of_one_account() =>
        Assert.Equal("comenzile de ștergere date din același cont sau, când înregistrarea nu arată contul, cele fără cont", RuleContracts.SeveralActs["FILE-DELETE-COMMAND"]);

    // ---- P3-3: after an accepted remote session, a command may be the act of the person at the other end ----

    private static TimelineEvent Archive(double minute) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "EventLog:Security", EventId = "4688", Provider = "Microsoft-Windows-Security-Auditing", EvidenceId = "EV-1",
        Locator = $"EventRecordID={Interlocked.Increment(ref _record)}", Summary = "t", Path = @"C:\Program Files\7-Zip\7z.exe", Process = "7z.exe", User = "ana",
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["NewProcessName"] = @"C:\Program Files\7-Zip\7z.exe", ["SubjectUserName"] = "ana", ["CommandLine"] = @"7z a E:\copie.zip C:\Date" },
    };

    [Fact]
    public void A_command_after_an_accepted_remote_session_says_that_the_person_connected_could_have_given_it()
    {
        using var zone = CaseClock.Use(Bucharest);
        Finding Copy(params TimelineEvent[] events)
        {
            int n = 0;
            return One(Wp14Rules.CopyOut(events, () => $"F-01{++n:D2}", new Wp14Input()), "MEDIA-COPY-COMMAND");
        }
        const string Limit = "De la 13:05 era acceptată o sesiune de la distanță, prin AnyDesk: comanda putea să o dea și cel conectat.";
        var given = Copy(Stick(0, "PROBA9999"), AnyDesk(5), Archive(20));
        Assert.Contains(Limit, given.Limitations);
        // the command came first, or the session is of the day before
        Assert.DoesNotContain(Copy(Stick(0, "PROBA9999"), AnyDesk(25), Archive(20)).Limitations, l => l.Contains("sesiune de la distanță", StringComparison.Ordinal));
        Assert.DoesNotContain(Copy(Stick(0, "PROBA9999"), AnyDesk(-1400), Archive(20)).Limitations, l => l.Contains("sesiune de la distanță", StringComparison.Ordinal));
        // the number of the finding about the tool, over the final list
        var tool = One(Run([AnyDesk(5)]), "REMOTE-TOOL-EXECUTED");
        Correlation.Relink([tool, given], () => "F-0999");
        Assert.Contains(Limit.Replace("prin AnyDesk:", $"prin AnyDesk ({tool.FindingId}):"), given.Limitations);
    }

    [Fact]
    public void A_remote_desktop_logon_counts_until_its_end_and_only_for_its_account()
    {
        using var zone = CaseClock.Use(Bucharest);
        TimelineEvent Logon(string user) => Sec(4624, 0, ("LogonType", "10"), ("TargetUserName", user), ("TargetLogonId", "0x77"));
        List<string> Of(params TimelineEvent[] events) => One(Correlation.Run(events), "PERSIST-TASK").Limitations.Where(l => l.Contains("sesiune de la distanță", StringComparison.Ordinal)).ToList();
        Assert.StartsWith("De la 13:00 era acceptată o sesiune de la distanță, prin Remote Desktop", Assert.Single(Of(Logon("ana"), TaskCreated(30))));
        Assert.Empty(Of(Logon("ana"), Sec(4634, 10, ("TargetUserName", "ana"), ("TargetLogonId", "0x77")), TaskCreated(30)));
        Assert.Empty(Of(Logon("ion"), TaskCreated(30)));
    }
}
