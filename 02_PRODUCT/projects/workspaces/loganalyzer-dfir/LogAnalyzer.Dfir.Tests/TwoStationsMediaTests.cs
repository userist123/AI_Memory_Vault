using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review R19B, 1: with the records of two computers in one case, a stick connected on one of them was named for a program, a command and a session of the other.</summary>
public sealed class TwoStationsMediaTests
{
    private const string A = "LAB-A", B = "LAB-B", Stick = "SanDisk Cruzer", Serial = "SERIE0001";
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 13, 0, 0, TimeSpan.Zero);
    private static int _row;

    private static TimelineEvent E(string host, string source, string id, double? minute, string user = "", string path = "", string semantics = "", params (string K, string V)[] fields)
    {
        var e = new TimelineEvent
        {
            Time = minute is { } m ? Timestamp.FromUtc(T0.AddMinutes(m).UtcDateTime, "", "test") : Timestamp.Unknown(), TimeSemantics = semantics, Source = source, EventId = id, Host = host, User = user, Path = path,
            EvidenceId = $"EV-{host}-{source.Split(':')[^1].Split('/')[0]}", Locator = $"row={Interlocked.Increment(ref _row)}", Summary = "s",
        };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    // a copied registry does not say its computer; the audit of devices does
    private static TimelineEvent Hive(string semantics, double minute) =>
        E("", "USB", "", minute, semantics: semantics, fields: [("Serial", Serial), ("DriveLetter", "E:"), ("FriendlyName", Stick)]);
    private static List<TimelineEvent> Registry() => [Hive("USB device last arrival (DEVPKEY 0066)", 0), Hive("USB device last removal (DEVPKEY 0067)", 60)];
    private static List<TimelineEvent> StickOn(string host) =>
        [.. Registry(), E(host, "EventLog:Security", "6416", 0, fields: [("DeviceId", $@"USBSTOR\DISK&VEN_SANDISK&PROD_CRUZER\{Serial}&0"), ("DeviceDescription", Stick)])];
    /// <summary>A record that only shows that the case has this computer too.</summary>
    private static TimelineEvent From(string host) => E(host, "EventLog:System", "6005", -300);
    private static TimelineEvent Started(string host, double minute, string program) => E(host, "EventLog:Security", "4688", minute, "ana.pop", program, fields: [("NewProcessName", program), ("CommandLine", program)]);
    private static TimelineEvent Typed(string host, double? minute, string command) => E(host, "PowerShellTranscript", "Command", minute, "ana.pop", fields: ("Command", command));
    private static TimelineEvent Logon(string host, double minute, string account) => E(host, "EventLog:Security", "4624", minute, fields: [("TargetUserName", account), ("LogonType", "2"), ("TargetLogonId", "0x3e9")]);

    private static List<Finding> Rules(params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input { Scope = W14.Classified() });
    }

    private static List<Finding> Copies(params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.CopyOut(events, () => $"F-{++n:D4}", new Wp14Input { Scope = W14.Classified() });
    }

    private static string All(Finding f) => string.Join("\n", [f.Title, f.PlainWhat, f.Description, .. f.Limitations, .. f.RecommendedNextSteps]);

    [Theory]
    [InlineData(A, true)]
    [InlineData(B, false)]
    public void A_program_ran_from_the_stick_only_on_the_computer_where_the_stick_was(string host, bool fromStick)
    {
        var found = Rules([.. StickOn(A), From(A), From(B), Started(host, 5, @"E:\Factura.pdf.exe")]);
        var f = Assert.Single(found, x => x.RuleId == "EXEC-DISGUISED-NAME");
        Assert.Equal(host, f.Host);
        Assert.Contains("a rulat de pe unitatea E:", f.PlainWhat);
        Assert.Equal(fromStick, All(f).Contains(Stick, StringComparison.Ordinal));
        // the letter was of a removable medium on the other computer only
        Assert.Equal(fromStick ? [A] : [], found.Where(x => x.RuleId == "EXEC-FROM-REMOVABLE").Select(x => x.Host));
    }

    [Theory]
    [InlineData(A)]
    [InlineData("")]
    public void With_one_computer_the_stick_is_named_as_before_and_no_computer_is_written(string host)
    {
        var f = Assert.Single(Rules([.. StickOn(A), Started(host, 5, @"E:\Factura.pdf.exe")]), x => x.RuleId == "EXEC-DISGUISED-NAME");
        Assert.Contains($"a rulat de pe unitatea E: (stick-ul „{Stick}”)", f.PlainWhat);
        Assert.Equal("", f.Host);
        var copy = Assert.Single(Copies([.. StickOn(A), Typed(host, 5, @"copy C:\Date\plan.docx E:\")]));
        Assert.Contains(Serial, copy.Description);
        Assert.Equal((Severity.High, ""), (copy.Severity, copy.Host));
    }

    [Fact]
    public void A_copy_command_names_the_stick_of_its_own_computer_only()
    {
        const string command = @"copy C:\Date\plan.docx E:\";
        var both = Copies([.. StickOn(A), From(B), Typed(A, 5, command), Typed(B, 5, command)]);
        var here = Assert.Single(both, f => f.Host == A);
        Assert.Equal(Severity.High, here.Severity);
        Assert.Contains(Serial, here.Description);
        var there = Assert.Single(both, f => f.Host == B);
        Assert.Equal(Severity.Info, there.Severity);
        Assert.DoesNotContain(Serial, All(there));
        Assert.Contains($"probele nu arată ce era unitatea E: pe calculatorul {B}", there.Description);
        Assert.Equal(2, both.Count);
    }

    [Fact]
    public void Where_the_computer_is_not_known_that_is_what_is_said()
    {
        const string command = @"copy C:\Date\plan.docx E:\";
        // the typed history does not say its computer
        var typed = Assert.Single(Copies([.. StickOn(A), From(A), From(B), E("", "PsReadLineHistory", "Command", null, "ana.pop", fields: ("RawLine", command))]));
        Assert.Equal((Severity.Medium, ""), (typed.Severity, typed.Host));
        Assert.Contains("probele nu arată pe care calculator s-a dat comanda", typed.Description);
        Assert.DoesNotContain(Serial, All(typed));
        // nothing ties the copied registry to one of the two
        var registry = Assert.Single(Copies([.. Registry(), From(A), From(B), Typed(A, 5, command)]));
        Assert.Equal((Severity.Medium, A), (registry.Severity, registry.Host));
        Assert.Contains($"dar probele nu arată că acela este {A}", registry.Description);
        Assert.DoesNotContain(Serial, All(registry));
        var run = Assert.Single(Rules([.. Registry(), From(A), From(B), Started(B, 5, @"E:\unealta.exe")]), f => f.RuleId == "EXEC-FROM-REMOVABLE");
        Assert.Contains("probele nu arată că este același calculator", run.PlainWhat);
        Assert.Contains("probele nu arată că este același calculator", run.Description);
    }

    [Fact]
    public void What_followed_a_connection_is_of_the_same_computer()
    {
        TimelineEvent here = Started(A, 12, @"C:\Users\user\Desktop\nota.exe"), there = Started(B, 10, @"C:\Users\user\Desktop\raport.exe");
        var f = Assert.Single(Rules([.. StickOn(A), From(B), here, there]), x => x.RuleId == "MEDIA-AFTER-CONNECT");
        Assert.Equal(A, f.Host);
        Assert.Contains("nota.exe", f.PlainWhat);
        Assert.DoesNotContain("raport.exe", All(f));
        Assert.DoesNotContain(Rules([.. StickOn(A), there]), x => x.RuleId == "MEDIA-AFTER-CONNECT");
        // the page of the medium says the same
        var lines = AfterConnect.DetailLines([.. StickOn(A), From(B), here, there], Serial);
        Assert.StartsWith($"Pe calculatorul {A}. Conectare ", lines[0]);
        Assert.DoesNotContain(lines, l => l.Contains("raport.exe", StringComparison.Ordinal));
        Assert.Equal(["Ce a urmat după conectare: probele nu arată pe care dintre calculatoarele din caz a fost conectat acest suport."], AfterConnect.DetailLines([.. Registry(), here, there], Serial));
        Assert.StartsWith("Conectare ", AfterConnect.DetailLines([.. StickOn(A), here], Serial)[0]);
    }

    [Fact]
    public void A_session_of_another_computer_is_not_a_candidate_for_the_use_of_the_stick()
    {
        var f = Assert.Single(Rules([.. StickOn(A), Logon(A, -30, "ana.pop"), Logon(B, -20, "ion.popescu")]), x => x.RuleId == "MEDIA-USAGE");
        Assert.Equal("ana.pop", f.User);
        Assert.DoesNotContain("ion.popescu", All(f));
        Assert.DoesNotContain(Rules([.. StickOn(A), Logon(B, -20, "ion.popescu")]), x => All(x).Contains("ion.popescu", StringComparison.Ordinal) || x.User.Contains("ion.popescu", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(A, 1)]
    [InlineData(B, 0)]
    public void The_network_of_another_computer_says_nothing_about_the_stick(string host, int findings)
    {
        int n = 0;
        TimelineEvent[] events = [.. StickOn(A), From(A), From(B), E(host, "EventLog:Microsoft-Windows-NetworkProfile/Operational", "10000", -20, fields: ("Name", "Firma")),
            E(host == A ? B : A, "EventLog:Microsoft-Windows-NetworkProfile/Operational", "10001", -10, fields: ("Name", "Firma")), E(host, "EventLog:Microsoft-Windows-NetworkProfile/Operational", "10001", 30, fields: ("Name", "Firma"))];
        var input = new Wp14Input { Scope = W14.Classified(), Media = W14.Media(W14.Row(Serial, zone: "ROSU")) };
        Assert.Equal(findings, Wp14Rules.Run(events, () => $"F-{++n:D4}", input).Count(f => f.RuleId == "MEDIA-ZONE-ROUNDTRIP"));
    }

    private static TimelineEvent Touched(string host, double minute, string file, string mask) => E(host, "EventLog:Security", "4663", minute, fields:
        [("SubjectUserName", "ana.pop"), ("ObjectType", "File"), ("ObjectName", file), ("AccessMask", mask), ("HandleId", mask), ("ProcessId", "0x2"), ("ProcessName", @"C:\Windows\explorer.exe")]);

    private static List<Finding> Exits(params TimelineEvent[] events)
    {
        int n = 0;
        var profile = new ProcedureProfile { ClassifiedFolders = [new ClassifiedFolderRow { Path = @"D:\Clasificat" }] };
        return [.. Wp14Rules.Run([.. StickOn(A), From(A), From(B), .. events], () => $"F-{++n:D4}", new Wp14Input { Scope = W14.Classified(), Profile = profile }).Where(f => f.RuleId.StartsWith("CLASSIFIED-EXPORT-", StringComparison.Ordinal))];
    }

    [Fact]
    public void A_classified_document_left_on_the_stick_only_from_the_computer_where_the_stick_was()
    {
        const string document = @"D:\Clasificat\plan.docx", read = "0x1", write = "0x2";
        // only read, while a stick was connected: a coincidence in time, on one and the same computer
        var near = Assert.Single(Exits(Touched(A, 2, document, read)));
        Assert.Equal("CLASSIFIED-EXPORT-TO-VERIFY", near.RuleId);
        Assert.Contains(Serial, near.Description);
        Assert.Empty(Exits(Touched(B, 2, document, read)));

        // written on E:, the letter of the stick on LAB-A and of an unknown drive on LAB-B
        var copied = Assert.Single(Exits(Touched(A, 2, document, read), Touched(A, 3, @"E:\plan.docx", write)));
        Assert.Equal("CLASSIFIED-EXPORT-UNJUSTIFIED", copied.RuleId);
        Assert.Contains($"E:\\plan.docx (SN {Serial})", copied.Description);
        var elsewhere = Assert.Single(Exits(Touched(B, 2, document, read), Touched(B, 3, @"E:\plan.docx", write)));
        Assert.Equal("CLASSIFIED-EXPORT-TO-VERIFY", elsewhere.RuleId);
        Assert.DoesNotContain(Serial, All(elsewhere));
        Assert.DoesNotContain("suport amovibil", elsewhere.Description);

        // a removable volume of LAB-B: which stick it was is not known, the one of LAB-A is not named
        var unknown = Assert.Single(Exits(Touched(B, 2, document, read), Touched(B, 3, @"\Device\HarddiskVolume9\plan.docx", write)));
        Assert.Contains("Din probe nu se știe pe care suport.", unknown.Description);
        Assert.DoesNotContain(Serial, All(unknown));
    }

    [Fact]
    public void A_file_trace_that_names_no_computer_is_tied_to_a_stick_by_its_volume_not_by_the_letter()
    {
        TimelineEvent Shortcut() => E("", "LNK", "", 10, path: @"E:\plan.docx", fields: [("LnkFileModifiedUtc", T0.AddMinutes(10).ToString("o")), ("DriveType", "REMOVABLE")]);
        int Files(params TimelineEvent[] events) { var media = Wp14Rules.ObservedUsb(events); return Wp14Rules.ActivityOfMedium(media, Assert.Single(media), events).Count; }
        Assert.Equal(1, Files([.. StickOn(A), Shortcut()]));
        Assert.Equal(0, Files([.. StickOn(A), From(B), Shortcut()]));
    }

    [Fact]
    public void The_same_delete_command_on_two_computers_is_two_findings_each_with_its_computer()
    {
        List<Finding> Deleted(params TimelineEvent[] events) { int n = 0; return DeletionFindings.Run(events, () => $"F-{++n:D4}"); }
        const string command = @"del C:\Users\user\Documents\contract.docx";
        var gone = E("", "USN", "", 6, path: "contract.docx", fields: [("FileName", "contract.docx"), ("Reason", "File delete | Close")]);
        var two = Deleted(Typed(A, 5, command), Typed(B, 5.5, command), gone);
        Assert.Equal([A, B], two.Select(f => f.Host).Order());
        // whose disk the journal is of is not known: its deletion is not told for either of the commands
        Assert.All(two, f => Assert.DoesNotContain("Jurnalul de modificări al discului arată ștergerea", f.Description));
        var one = Assert.Single(Deleted(Typed(A, 5, command), Typed(A, 5.5, command), gone));
        Assert.Equal("", one.Host);
        Assert.Contains("Jurnalul de modificări al discului arată ștergerea", one.Description);
    }
}
