using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.AI;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review 2026-12-22: the places that showed a command or a registry value with the password in it (the path of an account, the question put to the AI, the detail window with its copy and its PDF).</summary>
public sealed class ShownPasswordsTests
{
    private const string Password = "Wq7TopSecret", Share = @" & net use Z: \\10.0.0.5\c$ Wq7TopSecret /user:LAB\user";
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>A command whose password begins four characters before the place where a text is cut.</summary>
    private static string CutInside(int cut, string start = "cmd.exe /c echo ") => start + new string('x', cut - 4 - start.Length - Share.IndexOf(Password, StringComparison.Ordinal)) + Share;

    private static TimelineEvent Row(int minute, string id, string summary, params (string Key, string Value)[] fields)
    {
        var row = new TimelineEvent
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(minute), "x", "test"), Source = "EventLog:Security", Provider = "Microsoft-Windows-Security-Auditing", EvidenceId = "E-0001", EventId = id, Host = "LAB-PC",
            Locator = "record=" + id, Summary = summary,
        };
        foreach (var (k, v) in fields) row.Fields[k] = v;
        return row;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]   // the text of the graph is cut there: „Wq7T…” is half of the password
    public void The_path_of_an_account_shows_the_command_without_its_password(int cut)
    {
        const string sid = "S-1-5-21-1-2-3-1105";
        var command = cut == 0 ? "cmd.exe /c echo x" + Share : CutInside(cut);
        List<TimelineEvent> rows =
        [
            Row(0, "4624", "", ("TargetUserSid", sid), ("TargetUserName", "user"), ("TargetDomainName", "LAB"), ("TargetLogonId", "0x1a2b"), ("LogonType", "2")),
            Row(1, "4688", "", ("SubjectLogonId", "0x3e7"), ("TargetLogonId", "0x1a2b"), ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("NewProcessId", "0x1f4"), ("CommandLine", command)),
        ];
        var process = Assert.Single(Assert.Single(Assert.Single(IdentityGraph.Build(IdentityReconstruction.Build(rows), rows).Paths[sid]).Children).Children, n => n.Kind == "process");
        Assert.Contains("cmd.exe /c echo x", process.Text);
        Assert.DoesNotContain(Password[..4], process.Text);
        Assert.Equal(command, rows[1].Fields["CommandLine"]);   // the rules read the original
    }

    [Fact]
    public void The_catalog_for_the_AI_holds_no_password()
    {
        var finding = new Finding
        {
            FindingId = "F-0001", RuleId = "EVT-4688", Title = "Comandă: cmd.exe /c echo x" + Share, Description = CutInside(600), Classification = Classification.Direct, Confidence = Confidence.High,
            Severity = Severity.High, SupportingEvidence = [new("E-0001", "record=4688", "4688")],
        };
        var (items, _) = EvidenceReasoner.BuildCatalog([finding], [Row(1, "4688", CutInside(300))],
            [new AntiForensicCheck("AF01", "golit", "T1070.001", AntiForensicResult.Detected, CutInside(600), [])], []);
        var text = EvidenceReasoner.CatalogText(items);
        Assert.Equal(3, items.Count);
        Assert.DoesNotContain(Password[..4], text);
        Assert.Contains(SecretMask.Hidden, text);
        Assert.Contains(@"\\10.0.0.5\c$", text);
    }

    private static string Xml(string id, string data) =>
        $"<Event xmlns=\"http://schemas.microsoft.com/win/2004/08/events/event\"><System><EventID>{id}</EventID><Computer>LAB-PC</Computer></System><EventData>{data}</EventData></Event>";

    private static DetailSheet Shown(object item)
    {
        var sheet = DetailSheetBuilder.Build(item);
        Assert.Same(item, sheet.Source);
        return sheet;
    }

    [Fact]
    public void The_detail_window_of_an_event_hides_the_password_of_its_command_also_in_the_raw_form()
    {
        const string command = "net use Z: \\\\10.0.0.5\\c$ \"Wq7TopSecret &amp; 2\" /user:LAB\\user";
        var sheet = Shown(new ParsedEvent
        {
            EventId = 4688, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = T0, XmlData = Xml("4688", $"<Data Name=\"CommandLine\">{command}</Data>"),
            Message = "A new process has been created. Process Command Line: " + command.Replace("&amp;", "&"),
        });
        var text = sheet.ToPlainText();
        Assert.DoesNotContain(Password, text);
        Assert.Contains(@"\\10.0.0.5\c$", sheet.Raw);
        Assert.Contains(SecretMask.Hidden, sheet.Raw);
        Assert.Contains(SecretMask.Notice, sheet.Meaning);
        Assert.Contains(sheet.Fields, f => f.Name == "CommandLine" && f.Value.Contains(SecretMask.Hidden) && f.Value.Contains(@"/user:LAB\user"));
    }

    [Fact]
    public void The_password_of_a_damaged_event_is_hidden_too()
    {
        var whole = Xml("4688", "<Data Name=\"CommandLine\">net use Z: \\\\10.0.0.5\\c$ &quot;Wq7 TopSecret&quot; /user:LAB\\user</Data><Data Name=\"ProcessId\">0x1f4</Data>");
        var sheet = Shown(new ParsedEvent { EventId = 4688, ProviderName = "x", TimeCreated = T0, XmlData = whole[..whole.IndexOf("0x1f4", StringComparison.Ordinal)] });   // the end is missing
        Assert.DoesNotContain("TopSecret", sheet.ToPlainText());
        Assert.Contains(SecretMask.Hidden, sheet.Raw);
        Assert.Contains("<Data Name=\"CommandLine\">net use Z: \\\\10.0.0.5\\c$", sheet.Raw);
    }

    [Fact]
    public void The_event_that_writes_a_password_in_the_registry_does_not_show_it()
    {
        var sheet = Shown(new ParsedEvent
        {
            EventId = 4657, ProviderName = "Microsoft-Windows-Security-Auditing", TimeCreated = T0, Message = "A registry value was modified. Object Value Name: DefaultPassword New Value: Wq7TopSecret",
            XmlData = Xml("4657", "<Data Name=\"ObjectName\">\\REGISTRY\\MACHINE\\SOFTWARE\\Winlogon</Data><Data Name=\"ObjectValueName\">DefaultPassword</Data><Data Name=\"OldValue\">ab1</Data><Data Name=\"NewValue\">Wq7TopSecret</Data><Data Name=\"ProcessId\">ab1</Data>"),
        });
        var text = sheet.ToPlainText();
        Assert.DoesNotContain(Password, text);
        Assert.Contains("DefaultPassword", text);
        Assert.Equal(SecretMask.Hidden, Assert.Single(sheet.Fields, f => f.Name == "OldValue").Value);
        Assert.Contains("<Data Name=\"OldValue\">" + SecretMask.Hidden + "<", sheet.Raw);
        Assert.Contains("<Data Name=\"ProcessId\">ab1<", sheet.Raw);   // a short password is hidden in its own field, not everywhere
    }

    [Theory]
    [InlineData("Wq7TopSecret", "Wq7TopSecret")]
    [InlineData("hex(2):57,00,71,00,37,00,54,00,00,00", "Wq7T")]   // the window also says it in words
    [InlineData("ab1", "\"ab1\"")]
    public void A_registry_value_that_holds_a_password_is_not_shown(string data, string password)
    {
        var sheet = Shown(new RegistryArtifact { Category = "Winlogon", KeyPath = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", ValueName = "DefaultPassword", ValueData = data, HiveType = "SOFTWARE", LastWriteTime = T0 });
        var text = sheet.ToPlainText();
        Assert.DoesNotContain(password, text);
        Assert.DoesNotContain(data, text);
        Assert.Contains("DefaultPassword", text);
        Assert.Equal(SecretMask.Hidden, Assert.Single(sheet.Fields, f => f.Name == "Date").Value);
        Assert.Contains(SecretMask.Notice, sheet.Meaning);
    }

    [Fact]
    public void An_item_without_a_password_is_shown_as_it_is()
    {
        var item = new RegistryArtifact { Category = "Pornire", KeyPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", ValueName = "Agent „ș”", ValueData = "\"C:\\Program Files\\Agent\\agent.exe\" -p 1", HiveType = "SOFTWARE", LastWriteTime = T0 };
        var sheet = Shown(item);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(item, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), sheet.Raw);
        Assert.Equal(item.ValueData, Assert.Single(sheet.Fields, f => f.Name == "Date").Value);
        Assert.DoesNotContain(SecretMask.Notice, sheet.Meaning);
    }

    [Fact]
    public void The_events_listed_beside_an_event_show_no_half_of_a_password()
    {
        ParsedEvent Event(int minute, string message) => new()
        {
            EventId = 4688, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = T0.AddMinutes(minute), Message = message,
            XmlData = Xml("4688", "<Data Name=\"SubjectUserName\">user</Data><Data Name=\"SubjectLogonId\">0x1a2b</Data>"),
        };
        var (one, other) = (Event(0, "primul"), Event(1, CutInside(140)));
        var before = DetailSheetBuilder.EventCorpus;
        try
        {
            DetailSheetBuilder.EventCorpus = () => [one, other];
            var related = Assert.Single(Shown(one).Related);
            Assert.StartsWith("cmd.exe /c echo x", related.Summary);
            Assert.DoesNotContain(Password[..4], related.Summary);
        }
        finally { DetailSheetBuilder.EventCorpus = before; }
    }
}
