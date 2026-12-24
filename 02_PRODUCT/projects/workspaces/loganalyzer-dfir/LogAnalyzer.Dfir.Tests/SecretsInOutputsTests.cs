using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Memory;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Containment;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Wave 12 N2: no password can be read in what leaves the application (quotes, findings, report sentences, the containment report, the export for the vault), and the evidence keeps the
/// original text, because the rules and the hashes read it.
/// </summary>
public sealed class SecretsInOutputsTests : IDisposable
{
    private const string Password = "Wq7TopSecret", Command = @"C:\Windows\System32\net.exe use Z: \\10.0.0.5\c$ Wq7TopSecret /user:LAB\user";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ladfir_secrets_" + Guid.NewGuid().ToString("N"));

    public SecretsInOutputsTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    private static TimelineEvent Row(string source, string id, params (string Key, string Value)[] fields)
    {
        var row = new TimelineEvent
        {
            Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "x", "test"), Source = source, EvidenceId = "E-0001", EventId = id, Locator = "record=7",
            Summary = "Proces pornit: " + Command,
        };
        foreach (var (k, v) in fields) row.Fields[k] = v;
        return row;
    }

    private static Finding F(string description, string id = "F-0001", string rule = "EVT-4688") => new()
    {
        FindingId = id, RuleId = rule, Title = "Unealtă de administrare: " + description, Description = "Comanda: " + description, Classification = Classification.Direct, Confidence = Confidence.High,
        Severity = Severity.High, PlainWhat = "Cineva a rulat " + description, Process = description, ClassificationReason = "linia: " + description, AlternativeExplanations = ["un administrator a rulat " + description, "o altă explicație"],
        RecommendedNextSteps = ["Verificați: " + description], Limitations = ["văzută doar " + description],
        SupportingEvidence = [new("E-0001", "record=7", "4688: " + description, "", "CommandLine=" + description), new("E-0002", "record=9", "fără comandă")],
        AuditTrail = [new("severity.calibrated", "LogAnalyzer", "motiv: " + description)],
        Verification = new FindingVerification(StandardState.Supported, "", "", null),
    };

    private static string AllText(object o) => System.Text.Json.JsonSerializer.Serialize(o, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    [Fact]
    public void A_quote_hides_the_password_and_the_row_keeps_the_original()
    {
        var row = Row("EventLog:Security", "4688", ("NewProcessName", @"C:\Windows\System32\net.exe"), ("CommandLine", Command));
        var (quote, _, _) = EvidenceQuote.From(row);
        Assert.DoesNotContain(Password, quote);
        Assert.Contains(SecretMask.Hidden, quote);
        Assert.Contains(@"\\10.0.0.5\c$", quote);           // where the connection went stays readable
        Assert.Contains(@"/user:LAB\user", quote);
        Assert.Equal(Command, row.Fields["CommandLine"]);   // the rules and timeline.csv read this one
        Assert.Contains(Password, row.Summary);
    }

    [Fact]
    public void A_quote_that_is_cut_does_not_show_the_start_of_a_password()
    {
        // the cut at 400 characters would fall inside the password: masked first, cut after
        var command = "net user cineva \"" + new string('P', 500) + "\" /add";
        var (quote, _, _) = EvidenceQuote.From(Row("EventLog:Security", "4688", ("CommandLine", command)));
        Assert.DoesNotContain("PPP", quote);
        Assert.Contains("/add", quote);
    }

    [Theory]
    [InlineData("RawLine", "10:01 user curl -u admin:testWq7TopSecret https://10.0.0.5/x")]
    [InlineData("", "")]
    public void A_raw_line_and_a_summary_are_masked_too(string field, string value)
    {
        var row = field.Length > 0 ? Row("Artifact:History", "", (field, value)) : Row("Artifact:History", "");
        var (quote, _, _) = EvidenceQuote.From(row);
        Assert.DoesNotContain(Password, quote);
        Assert.Contains(SecretMask.Hidden, quote);
    }

    /// <summary>A task, a shortcut and a jump list keep the program and its arguments in two fields: what „user ana …” means is told by the other one.</summary>
    [Theory]
    [InlineData("ScheduledTask", "Command", @"C:\Windows\System32\net.exe", "user ana Wq7TopSecret /add", "Arguments=user ana ••• /add")]
    [InlineData("TaskCache", "Command", @"C:\Program Files\7-Zip\7z.exe", "a -pWq7TopSecret a.7z x", "Arguments=a -p••• a.7z x")]
    [InlineData("JumpList", "LnkTarget", @"C:\Windows\System32\net.exe", @"use Z: \\10.0.0.5\c$ Wq7TopSecret", @"Arguments=use Z: \\10.0.0.5\c$ •••")]
    [InlineData("LNK", "", @"C:\Windows\System32\net.exe", @"use Z: \\10.0.0.5\c$ Wq7TopSecret", @"Arguments=use Z: \\10.0.0.5\c$ •••")]
    [InlineData("ScheduledTask", "Command", "cmd.exe", "/c net user ana 'Wq7TopSecret & evil & rem '", "Arguments=/c net user ana ••• & evil & rem '")]
    public void The_arguments_kept_apart_from_their_program_are_read_with_it(string source, string programField, string program, string arguments, string expected)
    {
        var row = Row(source, "", ("ActionType", "Exec"), ("Arguments", arguments));
        if (programField.Length > 0) row.Fields[programField] = program;
        else row = new TimelineEvent { Time = row.Time, Source = source, EvidenceId = row.EvidenceId, Locator = row.Locator, Path = program, Summary = row.Summary, Fields = row.Fields };   // a shortcut has its target as the path of the row
        var (quote, _, _) = EvidenceQuote.From(row);
        Assert.Contains(expected, quote);
        Assert.DoesNotContain(Password, quote);
        List<EvidenceRef> refs = [new(row.EvidenceId, row.Locator, "")];
        EvidenceQuote.Bind(refs, EvidenceQuote.Index([row]));
        Assert.Equal(quote, SecretMask.Of(refs[0]).Quote);        // the finding is masked once more when it is bound: nothing changes
        Assert.Equal(arguments, row.Fields["Arguments"]);
        // a case of an older version has the two fields in the quote of its file
        Assert.DoesNotContain(Password, SecretMask.Of(new EvidenceRef("E-0001", "x", "", "", $"Command={program}; ActionType=Exec; Arguments={arguments}")).Quote);
    }

    /// <summary>The rules cut a long command for the text of a finding: cut before the mask, half of a password had no closing mark and stayed readable.</summary>
    [Fact]
    public void A_rule_that_cuts_a_command_hides_the_password_first()
    {
        var command = "powershell.exe -Command \"Set-MpPreference -DisableRealtimeMonitoring $true; $x = ConvertTo-SecureString 'Wq7TopSecret" + new string('q', 200) + "' -AsPlainText -Force\"";
        var row = Row("EventLog:Security", "4688", ("NewProcessName", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), ("CommandLine", command));
        var finding = Assert.Single(LogAnalyzer.Dfir.Analysis.Correlation.Run([row]), f => f.RuleId == "DEF-TAMPER");
        Assert.Contains("ConvertTo-SecureString •••", finding.Description);
        Assert.DoesNotContain(Password[..4], finding.Description);
        Assert.Equal(command, row.Fields["CommandLine"]);
    }

    /// <summary>The filtered timeline is saved in a file of its own, which is given away; the case keeps the row as it was read.</summary>
    [Fact]
    public void A_row_of_the_timeline_that_is_written_out_has_no_password()
    {
        var row = new TimelineEvent { Time = Timestamp.Unknown(), Source = "RunKey", EvidenceId = "E-0001", Locator = "l", Summary = "Run Demo = net user ana Wq7TopSecret /add" };
        var shown = SecretMask.Of(row);
        Assert.Equal("Run Demo = net user ana ••• /add", shown.Summary);
        Assert.Equal((row.Source, row.EvidenceId, row.Locator), (shown.Source, shown.EvidenceId, shown.Locator));
        Assert.EndsWith("Wq7TopSecret /add", row.Summary);
        Assert.Same(shown, SecretMask.Of(shown));
    }

    /// <summary>The event that writes a registry value has its name in one field and the password, alone, in another.</summary>
    [Theory]
    [InlineData("EventLog:Security", "4657", "ObjectValueName", "DefaultPassword", "NewValue")]
    [InlineData("EventLog:Microsoft-Windows-Sysmon/Operational", "13", "TargetObject", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\DefaultPassword", "Details")]
    public void A_registry_value_named_like_a_password_is_hidden_without_a_command(string source, string id, string nameField, string name, string contentField)
    {
        var (quote, _, _) = EvidenceQuote.From(Row(source, id, (nameField, name), (contentField, Password)));
        Assert.DoesNotContain(Password, quote);
        Assert.Contains($"{contentField}={SecretMask.Hidden}", quote);
        Assert.Contains("DefaultPassword", quote);          // what was changed stays readable
        var (other, _, _) = EvidenceQuote.From(Row(source, id, (nameField, name.Replace("DefaultPassword", "DefaultUserName")), (contentField, "cineva")));
        Assert.Contains($"{contentField}=cineva", other);
    }

    [Fact]
    public void A_reference_without_a_row_in_the_timeline_is_masked_too()
    {
        List<EvidenceRef> refs = [new("E-0009", "pid=5", "proces: " + Command, "", "linia: " + Command)];
        EvidenceQuote.Bind(refs, new Dictionary<(string, string), TimelineEvent>());
        Assert.DoesNotContain(Password, refs[0].Quote + refs[0].Description);
        Assert.Equal(("E-0009", "pid=5"), (refs[0].EvidenceId, refs[0].Locator));
    }

    [Fact]
    public void Every_text_of_a_finding_is_masked_and_the_finding_of_the_rule_stays_as_it_was()
    {
        var original = F(Command);
        var before = AllText(original);
        var shown = SecretMask.Of(original);

        Assert.DoesNotContain(Password, AllText(shown));
        Assert.Contains(@"\\10.0.0.5\c$", shown.Description);
        Assert.Equal((original.FindingId, original.RuleId, original.Severity, original.Confidence, original.SupportingEvidence.Count), (shown.FindingId, shown.RuleId, shown.Severity, shown.Confidence, shown.SupportingEvidence.Count));
        Assert.Equal("o altă explicație", shown.AlternativeExplanations[1]);
        Assert.Equal("fără comandă", shown.SupportingEvidence[1].Description);
        Assert.Equal(before, AllText(original));            // the object the rules wrote is not changed
        Assert.Contains(Password, before);
        Assert.Same(shown, SecretMask.Of(shown));           // nothing left to hide: no second copy
        var clean = F("notepad.exe a.txt");
        Assert.Same(clean, SecretMask.Of(clean));
    }

    /// <summary>A text added to the model later is masked without a change here: the copy walks over the properties, and this test over what it left.</summary>
    [Fact]
    public void No_text_property_of_a_finding_is_forgotten()
    {
        var f = F("x");
        var texts = typeof(Finding).GetProperties().Where(p => p.PropertyType == typeof(string) && p.SetMethod is not null && p.Name is not (nameof(Finding.FindingId) or nameof(Finding.RuleId))).ToList();
        foreach (var p in texts) p.SetValue(f, Command);
        var lists = typeof(Finding).GetProperties().Where(p => p.PropertyType == typeof(List<string>) && p.SetMethod is not null).ToList();
        foreach (var p in lists) p.SetValue(f, new List<string> { Command });
        Assert.True(texts.Count > 10 && lists.Count > 4);
        Assert.DoesNotContain(Password, AllText(SecretMask.Of(f)));
    }

    [Fact]
    public void The_sentences_of_the_report_hide_the_password_and_the_report_says_so_once()
    {
        var f = F(Command);
        var hit = new DetectionResult("R-1", "1", "", DetectionKind.Ioc, "Regulă", "E-0001", "record=7", "", Command, Classification.Direct, Confidence.High, "");
        var row = Row("EventLog:Security", "4688", ("CommandLine", Command));
        var texts = new List<string>
        {
            InvestigationReportText.Plain(f),
            InvestigationReportText.PeopleLine(new PersonStoryLine(null, "A rulat " + Command, Severity.High, f.FindingId), [f]),
        };
        Assert.All(texts, t => Assert.DoesNotContain(Password, t));
        Assert.Contains(SecretMask.Hidden, texts[1]);

        var ws = CaseWorkspace.Create(Path.Combine(_root, "case"), new CaseInfo
        {
            CaseId = "INC-N2", Name = "Caz",
            Scope = new CaseScope
            {
                Purpose = "test", PeriodFromUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), SystemsInScope = ["LAB-PC"],
                Approver = "aprobator", LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified,
            },
        });
        var r = new InvestigationResult { Case = ws };
        Assert.Null(InvestigationReportText.PasswordNotice(r));
        r.Findings.Add(F("notepad.exe a.txt"));
        Assert.Null(InvestigationReportText.PasswordNotice(r));             // no password: no sentence about passwords
        r.Findings.Add(SecretMask.Of(f));
        Assert.Equal(SecretMask.Notice, InvestigationReportText.PasswordNotice(r));   // also when the findings were masked before
        r.Findings.Clear();
        r.Detections.Add(hit);
        Assert.Equal(SecretMask.Notice, InvestigationReportText.PasswordNotice(r));
        // the same sentence is written for a session of live logs, which has no case
        Assert.DoesNotContain("caz", SecretMask.Notice + SecretMask.NotChecked);
        Assert.Contains(Password, row.Fields["CommandLine"]);
    }

    /// <summary>The masked timeline and the masked exports go through the masker of identifiers: it hides the passwords too, and the same text twice changes nothing.</summary>
    [Fact]
    public void A_masked_output_has_no_password_either()
    {
        var masker = new PiiMasker();
        var shown = masker.Mask("Proces pornit: " + Command);
        Assert.DoesNotContain(Password, shown);
        Assert.Contains(SecretMask.Hidden, shown);
        Assert.Equal(shown, masker.Mask(shown));
        var row = Row("EventLog:Security", "4688", ("CommandLine", Command));
        Assert.DoesNotContain(Password, AllText(masker.Mask(row)));
        Assert.Equal(Command, row.Fields["CommandLine"]);
    }

    [Fact]
    public void The_export_for_the_vault_has_no_password()
    {
        List<EvidenceItem> evidence = [.. new[] { "E-0001", "E-0002" }.Select(id => new EvidenceItem { EvidenceId = id, CaseId = "INC-N2", Source = "test", SourceType = "evtx", Sha256 = new string('a', 64) })];
        var (proposals, refused) = VaultExport.FromCase("INC-N2", evidence, [F(Command)], [], [], "test");
        Assert.Empty(refused);
        Assert.Contains(proposals, p => p.Title.Contains("EVT-4688"));
        Assert.DoesNotContain(Password, AllText(proposals));
        Assert.Contains(SecretMask.Hidden, AllText(proposals));
    }

    [Fact]
    public void The_containment_report_hides_the_password_and_says_it_once()
    {
        var scan = new ProcessScanReport { Process = new(5, "net.exe", @"C:\Windows\System32\net.exe", Command, 4, "cmd.exe", @"C:\Windows\System32\cmd.exe", null, "user") };
        scan.SuspicionReasons.Add("rulat cu " + Command);
        scan.Persistence.Add(new("Run", @"HKCU\...\Run", Command));
        ProcessIncident Incident(string trigger, ProcessScanReport? s, params Finding[] findings) =>
            new() { IncidentId = "INC-1", CaseId = "C-1", ProgramPath = @"C:\Windows\System32\net.exe", Trigger = trigger, Scan = s, Findings = [.. findings] };

        Assert.Null(IncidentPdfReport.PasswordNotice(Incident("alertă", null)));
        Assert.Equal(SecretMask.Notice, IncidentPdfReport.PasswordNotice(Incident("alertă", scan)));
        Assert.Equal(SecretMask.Notice, IncidentPdfReport.PasswordNotice(Incident("alertă", null, F(Command))));
        Assert.Equal(SecretMask.Notice, IncidentPdfReport.PasswordNotice(Incident("alertă: " + Command, null)));

        var pdf = Path.Combine(_root, "incident.pdf");
        IncidentPdfReport.Write(Incident("alertă: " + Command, scan, F(Command)), pdf, "containment", "LAB-PC");
        Assert.True(new FileInfo(pdf).Length > 5_000);
        Assert.Contains(Password, scan.Process.CommandLine);    // the incident of the case keeps the original
    }
}
