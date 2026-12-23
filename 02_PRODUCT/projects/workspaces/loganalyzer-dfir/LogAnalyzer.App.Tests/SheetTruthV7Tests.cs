using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The sheet of a row says what happened in words (testers T8 and T9, 23.12.2026).</summary>
public sealed class SheetTruthV7Tests
{
    private const string Security = "Microsoft-Windows-Security-Auditing";

    [Fact]
    public void An_event_of_a_csv_export_is_related_by_what_its_text_says_and_never_told_it_has_no_account()
    {
        static ParsedEvent Csv(int id, int minute, string message) => new() { EventId = id, ProviderName = Security, MachineName = "LAB-PC", TimeCreated = new System.DateTime(2026, 3, 1, 10, minute, 0, System.DateTimeKind.Utc), Message = message };
        var used = Csv(4663, 0, "An attempt was made to access an object.\r\n\r\nSubject:\r\n\tAccount Name:\t\tion\r\n\tLogon ID:\t\t0x5A1C0\r\n");
        var cleared = Csv(1102, 1, "The audit log was cleared.\r\nSubject:\r\n\tAccount Name:\tion\r\n\tLogon ID:\t0x5A1C0\r\n");
        var bare = Csv(4663, 0, "An attempt was made to access an object.");
        var before = DetailSheetBuilder.EventCorpus;
        try
        {
            DetailSheetBuilder.EventCorpus = () => [used, cleared];
            var sheet = DetailSheetBuilder.Build(used);
            Assert.Same(cleared, Assert.Single(sheet.Related).Source);
            Assert.Contains("export CSV", sheet.RelatedScope);
            var none = DetailSheetBuilder.Build(bare);
            Assert.Contains("export CSV", none.RelatedScope);
            Assert.DoesNotContain("nu are câmpuri după care", none.RelatedScope);
        }
        finally { DetailSheetBuilder.EventCorpus = before; }
    }

    [Fact]
    public void In_4688_the_process_id_is_the_one_that_started_the_new_process()
    {
        var sheet = DetailSheetBuilder.Build(new ParsedEvent { EventId = 4688, ProviderName = Security, XmlData = "<Event><EventData><Data Name=\"NewProcessId\">0x10</Data><Data Name=\"ProcessId\">0x20</Data></EventData></Event>" });
        Assert.Contains(sheet.Shown, f => f.Label == "ID-ul procesului care l-a pornit" && f.Value == "0x20");
        Assert.Contains(sheet.Shown, f => f.Label == "ID-ul procesului nou" && f.Value == "0x10");
    }

    [Fact]
    public void A_deleted_file_of_the_change_journal_says_so_and_its_values_are_words()
    {
        var row = new TimelineEvent
        {
            Time = Timestamp.FromUtc(new System.DateTime(2026, 3, 1, 10, 0, 0, System.DateTimeKind.Utc), "", "test"), Source = "USN", EvidenceId = "E1", Path = "plan.lnk",
            Summary = "USN: plan.lnk — File delete | Close", TimeSemantics = "change journal record (operation closed)", Classification = Classification.Direct,
        };
        row.Fields["ReasonCode"] = "0x80000200";
        var sheet = DetailSheetBuilder.Build(row);
        var text = sheet.ToPlainText();
        Assert.StartsWith("Șters: ", sheet.Title);
        Assert.StartsWith("Fișierul a fost șters", sheet.Meaning[0]);
        Assert.DoesNotContain("nu are încă o explicație", text);
        var shown = string.Join("\n", System.Linq.Enumerable.Select(sheet.Shown, f => f.Label + ": " + f.Value));
        Assert.DoesNotContain("change journal record", shown);
        Assert.DoesNotContain("IsKnown", shown);
        Assert.DoesNotContain(": Low", shown);
        Assert.DoesNotContain(": Direct", shown);
    }

    [Fact]
    public void A_check_has_no_line_about_a_missing_time_and_no_unknown_cause()
    {
        var sheet = DetailSheetBuilder.Build(new ControlCheck("C1", "Audit", "Titlu", ControlStatus.Conform, "d", [], "r"));
        Assert.Equal("", sheet.TimeText);
        Assert.DoesNotContain("Necunoscuta", sheet.ToPlainText());
        var unread = DetailSheetBuilder.Build(new ControlCheck("C1", "Audit", "Titlu", ControlStatus.Nedeterminat, "d", [], "r") { Cause = UndeterminedCause.SursaNecitita });
        Assert.Contains(unread.Shown, f => f.Value == "o sursă necesară nu a putut fi citită");
    }

    [Fact]
    public void The_procedure_of_an_alert_is_what_its_rule_wrote_to_check() =>
        Assert.Equal("Verificați cine a rulat scriptul.", AlertSteps.Of("Pe LAB-PC a rulat un script. O fac și unelte cinstite. Verificați cine a rulat scriptul."));

    [Fact]
    public void The_sheet_opens_on_the_meaning_and_the_notes_close_with_escape_below_the_header()
    {
        var sheet = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "GenericDetailWindow.xaml"));
        Assert.True(sheet.IndexOf("Header=\"Ce înseamnă\"", System.StringComparison.Ordinal) < sheet.IndexOf("Header=\"Toate câmpurile\"", System.StringComparison.Ordinal));
        var notes = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "Controls", "AnalystNotesDrawer.xaml"));
        Assert.Contains("<KeyBinding Key=\"Escape\" Command=\"{Binding CloseAnalystDrawerCommand}\"/>", notes);
        Assert.Contains("Margin=\"0,64,0,0\"", notes);
        Assert.DoesNotMatch(@"FontSize=""(9|10|11)(\.\d)?""", notes);
    }
}
