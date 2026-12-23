using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T1-5 (wave 13): a command that packs or copies files onto a removable medium is a finding that says what the drive letter was at that hour, and an incident begins with the program started from the stick.</summary>
public sealed class P5CopyOutTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    // ---- the reader of commands ----

    [Theory]
    [InlineData(@"Compress-Archive -Path $env:USERPROFILE\Documents\Proiect -DestinationPath E:\copie.zip", CopyKind.Pack, @"$env:USERPROFILE\Documents\Proiect", @"E:\copie.zip")]
    [InlineData(@"Compress-Archive C:\Date E:\copie.zip -Force", CopyKind.Pack, @"C:\Date", @"E:\copie.zip")]
    [InlineData(@"Compress-Archive -DestinationPath 'E:\copie noua.zip' -LiteralPath 'C:\Date noi'", CopyKind.Pack, @"C:\Date noi", @"E:\copie noua.zip")]
    [InlineData(@"copy C:\Date\plan.docx E:\", CopyKind.Copy, @"C:\Date\plan.docx", @"E:\")]
    [InlineData(@"cmd.exe /c ""copy /y C:\Date\plan.docx E:\plan.docx""", CopyKind.Copy, @"C:\Date\plan.docx", @"E:\plan.docx")]
    [InlineData(@"cmd /c copy C:\Date\plan.docx E:\ > nul 2>&1", CopyKind.Copy, @"C:\Date\plan.docx", @"E:\")]
    [InlineData(@"C:\Windows\System32\xcopy.exe C:\Date E:\Date /E /H /Y", CopyKind.Copy, @"C:\Date", @"E:\Date")]
    [InlineData(@"robocopy ""C:\Date"" ""E:\"" /E /MT:16", CopyKind.Copy, @"C:\Date", @"E:\")]
    [InlineData(@"robocopy C:\Date E:\Date /MOVE", CopyKind.Move, @"C:\Date", @"E:\Date")]
    [InlineData(@"Copy-Item -Recurse -Path C:\Date -Destination E:\", CopyKind.Copy, @"C:\Date", @"E:\")]
    [InlineData(@"Copy-Item C:\Date\a.txt, C:\Date\b.txt E:\", CopyKind.Copy, @"C:\Date\a.txt, C:\Date\b.txt", @"E:\")]
    [InlineData(@"Get-ChildItem C:\Date -Recurse | ForEach-Object{Copy-Item $_.FullName E:\}", CopyKind.Copy, @"$_.FullName", @"E:\")]
    [InlineData(@"powershell.exe -NoProfile -Command ""Copy-Item C:\Date E:\ -Recurse""", CopyKind.Copy, @"C:\Date", @"E:\")]
    [InlineData(@"""C:\Program Files\7-Zip\7z.exe"" a -t7z -mx9 E:\arhiva.7z C:\Date", CopyKind.Pack, @"C:\Date", @"E:\arhiva.7z")]
    [InlineData(@"& 'C:\Program Files\7-Zip\7z.exe' a E:\arhiva.7z C:\Date", CopyKind.Pack, @"C:\Date", @"E:\arhiva.7z")]
    [InlineData(@"rar.exe a -r E:\arhiva.rar C:\Date", CopyKind.Pack, @"C:\Date", @"E:\arhiva.rar")]
    [InlineData(@"tar -czf E:\arhiva.tgz C:\Date", CopyKind.Pack, @"C:\Date", @"E:\arhiva.tgz")]
    [InlineData(@"move C:\Date\plan.docx E:\", CopyKind.Move, @"C:\Date\plan.docx", @"E:\")]
    [InlineData("Copy-Item `\r\n  C:\\Date `\r\n  E:\\", CopyKind.Copy, @"C:\Date", @"E:\")]
    public void A_copy_command_is_read_with_its_source_and_its_destination(string text, CopyKind kind, string source, string destination)
    {
        var c = Assert.Single(CopyCommands.Read(text));
        Assert.Equal((kind, source, destination, "E"), (c.Kind, c.Source, c.Destination, c.DestinationLetter));
    }

    [Theory]
    [InlineData(@"echo copy C:\Date\plan.docx E:\")]
    [InlineData(@"# Copy-Item C:\Date E:\")]
    [InlineData(@"rem copy C:\Date\plan.docx E:\")]
    [InlineData(@"robocopy C:\Date E:\Date /L")]
    [InlineData(@"Copy-Item C:\Date E:\ -WhatIf")]
    [InlineData(@"7z.exe x E:\arhiva.7z")]
    [InlineData(@"tar -xf E:\arhiva.tar")]
    [InlineData(@"notepad.exe E:\copy.txt")]
    [InlineData(@"Write-Host ""Copy-Item C:\Date E:\""")]
    [InlineData("$text = @\"\r\ncopy C:\\Date E:\\\r\n\"@")]
    [InlineData("")]
    [InlineData(null)]
    public void What_copies_nothing_is_no_copy_command(string? text) => Assert.Empty(CopyCommands.Read(text));

    [Theory]
    [InlineData("copy \"C:\\Date E:\\")]
    [InlineData("copy (((((( E:\\")]
    [InlineData("Copy-Item ${ E:\\ @( ' \" `")]
    public void Broken_text_does_not_stop_the_reading(string text) => _ = CopyCommands.Read(text + new string('(', 70_000) + new string('"', 5));

    // ---- the finding ----

    private static TimelineEvent E(string source, string id, DateTimeOffset? at, string locator, string user, params (string K, string V)[] fields)
    {
        var e = new TimelineEvent
        {
            Time = at is { } t ? Timestamp.FromUtc(t.UtcDateTime, "", "test") : Timestamp.Unknown(), Source = source, EventId = id, EvidenceId = "EV-" + source.Split(':')[^1].Split('/')[0], Locator = locator, Summary = "s", User = user, Host = "LAB-PC",
        };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static TimelineEvent Usb(string semantics, DateTimeOffset at) => new()
    {
        Time = Timestamp.FromUtc(at.UtcDateTime, "", "test"), TimeSemantics = semantics, Source = "USB", EvidenceId = "EV-SYS", Locator = semantics, Summary = "usb",
        Fields = { ["Serial"] = "SERIE0001", ["DriveLetter"] = "E:", ["FriendlyName"] = "Stick de probă" },
    };

    private static List<TimelineEvent> Stick() => [Usb("USB device last arrival (DEVPKEY 0066)", T0), Usb("USB device last removal (DEVPKEY 0067)", T0.AddHours(1))];

    private const string Pack = @"Compress-Archive -Path C:\Date\Proiect -DestinationPath E:\copie.zip";

    private static List<Finding> Run(IEnumerable<TimelineEvent> events, ClassificationLevel level = ClassificationLevel.Classified)
    {
        int n = 0;
        return Wp14Rules.CopyOut(events.ToList(), () => $"F-{++n:D4}", new Wp14Input { Scope = new CaseScope { Classification = level } });
    }

    [Fact]
    public void Packing_onto_a_stick_that_was_connected_is_a_serious_finding_with_the_stick_and_the_hour()
    {
        // the same command in the transcript (with an hour) and in the typed history (without one) is one act
        var f = Assert.Single(Run([.. Stick(), E("PowerShellTranscript", "Command", T0.AddMinutes(30), "line=20", "user", ("Command", Pack)), E("PsReadLineHistory", "Command", null, "line=3", "user", ("RawLine", Pack))]));
        Assert.Equal(("MEDIA-COPY-COMMAND", Severity.High, "T1052.001", T0.AddMinutes(30)), (f.RuleId, f.Severity, f.MitreTechniqueId, f.FirstSeenUtc!.Value));
        Assert.Contains(@"E:\copie.zip", f.Title);
        Assert.Contains("pe un suport amovibil", f.Title);
        Assert.Contains("SERIE0001", f.Description);
        Assert.Contains("nu că fișierele au ajuns pe suport", f.Description);
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.Equal("user", f.User);
        Assert.Equal(Severity.Medium, Assert.Single(Run([.. Stick(), E("PowerShellTranscript", "Command", T0.AddMinutes(30), "line=20", "user", ("Command", Pack))], ClassificationLevel.Unclassified)).Severity);
    }

    /// <summary>The typed history never writes an hour: it supports the act and leaves the hour of the transcript as sure as it was (review 2026-12-23).</summary>
    [Fact]
    public void The_typed_history_does_not_make_the_hour_of_the_transcript_doubtful()
    {
        List<TimelineEvent> events = [.. Stick(), E("PowerShellTranscript", "Command", T0.AddMinutes(30), "line=20", "user", ("Command", Pack)), E("PsReadLineHistory", "Command", null, "line=3", "user", ("RawLine", Pack))];
        var f = Assert.Single(Run(events));
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.Equal(0, TimeReliability.Apply([f], events));
        Assert.Equal(Confidence.High, f.Confidence);
        Assert.DoesNotContain(f.Limitations, l => l.Contains("Ora nu este de încredere", StringComparison.Ordinal));
    }

    [Fact]
    public void The_same_words_typed_by_two_people_are_two_findings()
    {
        var two = Run([.. Stick(), E("PowerShellTranscript", "Command", T0.AddMinutes(30), "line=20", @"LAB-PC\user", ("Command", Pack)), E("PsReadLineHistory", "Command", null, "line=3", "user", ("RawLine", Pack)), E("PsReadLineHistory", "Command", null, "line=9", "user2", ("RawLine", Pack))]);
        Assert.Equal(2, two.Count);
        Assert.Equal(2, two.Single(f => f.Severity == Severity.High).SupportingEvidence.Count);
        Assert.Equal("user2", two.Single(f => f.Severity == Severity.Medium).User);
    }

    [Theory]
    [InlineData("EventLog:Security", "4688", "CommandLine")]
    [InlineData("EventLog:Microsoft-Windows-Sysmon/Operational", "1", "CommandLine")]
    [InlineData("EventLog:Microsoft-Windows-PowerShell/Operational", "4104", "ScriptBlockText")]
    [InlineData("RunMRU", "", "Command")]
    public void Every_source_that_keeps_a_command_is_read(string source, string id, string field) =>
        Assert.Equal(Severity.High, Assert.Single(Run([.. Stick(), E(source, id, T0.AddMinutes(5), "r=1", "user", (field, @"xcopy C:\Date E:\ /E"), ("NewProcessName", @"C:\Windows\System32\xcopy.exe"), ("Image", @"C:\Windows\System32\xcopy.exe"))])).Severity);

    [Fact]
    public void A_letter_that_was_removable_at_another_time_is_said_so_and_weighs_less()
    {
        var after = Assert.Single(Run([.. Stick(), E("PowerShellTranscript", "Command", T0.AddHours(5), "line=20", "user", ("Command", Pack))]));
        Assert.Equal(Severity.Medium, after.Severity);
        Assert.Contains("probele nu arată că era și la ora comenzii", after.Description);
        Assert.Contains("fusese scos la", after.Description);
        var noHour = Assert.Single(Run([.. Stick(), E("PsReadLineHistory", "Command", null, "line=3", "user", ("RawLine", Pack))]));
        Assert.Equal(Severity.Medium, noHour.Severity);
        Assert.Contains("ora comenzii nu este înregistrată", noHour.Description);
        Assert.Null(noHour.FirstSeenUtc);
    }

    [Fact]
    public void A_letter_the_case_does_not_know_is_only_information_and_a_known_disk_is_nothing()
    {
        var command = E("PowerShellTranscript", "Command", T0, "line=20", "user", ("Command", Pack));
        var f = Assert.Single(Run([command]));
        Assert.Equal((Severity.Info, ""), (f.Severity, f.MitreTechniqueId));
        Assert.Contains("probele nu arată ce era unitatea E:", f.Description);
        var disk = new TimelineEvent { Time = Timestamp.FromUtc(T0.UtcDateTime, "", "test"), Source = "LNK", EvidenceId = "EV-L", Locator = "lnk", Summary = "s", Path = @"E:\Arhiva\x.docx", Fields = { ["DriveType"] = "FIXED" } };
        Assert.Empty(Run([command, disk]));
    }

    [Theory]
    [InlineData(@"copy E:\plan.docx C:\Date\")]
    [InlineData(@"copy E:\plan.docx E:\copie\plan.docx")]
    [InlineData(@"copy C:\Date\plan.docx C:\Date\copie.docx")]
    public void Copying_from_the_stick_or_inside_one_drive_is_not_data_that_left(string command) =>
        Assert.Empty(Run([.. Stick(), E("PowerShellTranscript", "Command", T0.AddMinutes(5), "line=20", "user", ("Command", command))]));

    [Fact]
    public void A_password_in_the_command_is_not_printed()
    {
        var f = Assert.Single(Run([.. Stick(), E("EventLog:Security", "4688", T0.AddMinutes(5), "r=1", "user", ("NewProcessName", @"C:\7z.exe"), ("CommandLine", @"7z.exe a -pTajna123 E:\a.7z C:\Date"))]));
        Assert.DoesNotContain("Tajna123", f.Title + f.Description + f.PlainWhat + string.Join(" ", f.SupportingEvidence.Select(e => e.Description)) + string.Join(" ", f.AirGap!.Evidence));
    }

    // ---- the chain ----

    private static Finding F(string id, string rule, int minutes, Severity severity = Severity.High, SemanticType? type = null, string title = "titlu")
    {
        var f = new Finding { FindingId = id, RuleId = rule, Title = title.Length > 0 ? title + " " + id : id, Description = "d", Severity = severity, FirstSeenUtc = T0.AddMinutes(minutes) };
        if (type is { } t) f.SemanticType = t;
        return f;
    }

    private static List<Finding> Relink(params Finding[] found) { int n = 90; return Correlation.Relink(found, () => $"F-{++n:D4}"); }

    [Fact]
    public void The_chain_begins_with_the_program_started_from_the_stick_and_holds_the_copy()
    {
        var old = new Finding { FindingId = "F-0004", RuleId = "INCIDENT-CHAIN", Title = "Lanț vechi", Description = "x", Severity = Severity.High, RelatedFindingIds = ["F-0001", "F-0002", "F-0003"] };
        var all = Relink(F("F-0001", "EXEC-USERPATH-CORRELATED", 4), F("F-0002", "PERSIST-TASK", 6), F("F-0003", "REMOTE-TOOL-EXECUTED", 25), old,
            F("F-0010", "EXEC-FROM-REMOVABLE", 3, type: SemanticType.Execution), F("F-0011", "MEDIA-COPY-COMMAND", 40), F("F-0012", "MEDIA-UNKNOWN", 1));
        var chain = Assert.Single(all, f => f.RuleId == "INCIDENT-CHAIN");
        Assert.Equal("F-0004", chain.FindingId);
        Assert.Equal(["F-0010", "F-0001", "F-0002", "F-0003", "F-0011"], chain.RelatedFindingIds);
        Assert.Equal((T0.AddMinutes(3), T0.AddMinutes(40)), (chain.FirstSeenUtc!.Value, chain.LastSeenUtc!.Value));
        Assert.Equal(7, all.Count);
    }

    [Fact]
    public void On_an_unclassified_station_the_steps_of_the_stick_join_a_chain_but_never_make_one()
    {
        var stick = F("F-0010", "EXEC-FROM-REMOVABLE", 3, Severity.Medium, SemanticType.Execution);
        var copy = F("F-0011", "MEDIA-COPY-COMMAND", 40, Severity.Medium);
        var chain = Assert.Single(Relink(F("F-0001", "EXEC-USERPATH-CORRELATED", 4), F("F-0002", "PERSIST-TASK", 6), F("F-0003", "REMOTE-TOOL-EXECUTED", 25), stick, copy), f => f.RuleId == "INCIDENT-CHAIN");
        Assert.Equal("F-0010", chain.RelatedFindingIds[0]);
        Assert.Equal("F-0011", chain.RelatedFindingIds[^1]);
        Assert.DoesNotContain(Relink(F("F-0001", "PERSIST-TASK", 4), F("F-0002", "REMOTE-TOOL-EXECUTED", 6), stick, copy), f => f.RuleId == "INCIDENT-CHAIN");
        // seen on the stick is not run from it; a copy from another day is another story
        var seen = F("F-0010", "EXEC-FROM-REMOVABLE", 3, Severity.Medium, SemanticType.Presence);
        var later = F("F-0011", "MEDIA-COPY-COMMAND", 2000, Severity.Medium);
        Assert.Equal(["F-0001", "F-0002", "F-0003"], Assert.Single(Relink(F("F-0001", "EXEC-USERPATH-CORRELATED", 4), F("F-0002", "PERSIST-TASK", 6), F("F-0003", "REMOTE-TOOL-EXECUTED", 25), seen, later), f => f.RuleId == "INCIDENT-CHAIN").RelatedFindingIds);
    }
}
