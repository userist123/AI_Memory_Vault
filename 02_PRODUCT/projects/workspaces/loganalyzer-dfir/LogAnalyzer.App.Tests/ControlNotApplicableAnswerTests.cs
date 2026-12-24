using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The fourth answer of the controller's questions, „Nu se aplică”, with its reason and the label of the box (T10-10, T12-17).</summary>
[Collection("LicenseGate")]
public sealed class ControlNotApplicableAnswerTests
{
    private static ManualCheckItem Q(ControlBench b, string id) => b.Vm.ManualItems.Single(x => x.Check.Id == id);
    private static void ShowResult(ControlBench b) => typeof(StationControlViewModel).GetMethod("BuildResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(b.Vm, null);

    [Fact]
    public void Nu_se_aplica_counts_only_with_its_reason_and_the_page_counts_again_when_it_is_written()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        ShowResult(b);
        var (headline, level) = (b.Vm.Result!.Headline, b.Vm.Result.Level);
        var m = Q(b, "M04");
        Assert.Equal(("Observație:", "Observație la această verificare", ""), (m.NoteLabel, m.NoteName, m.ReasonMissing));

        m.IsNotApplicable = true;
        Assert.Equal("Motivul:", m.NoteLabel);
        Assert.StartsWith("Scrieți motivul", m.ReasonMissing);
        Assert.Equal(new ManualCheckResult("M04", ManualAnswer.NotAnswered, ""), m.ToResult());
        Assert.DoesNotContain("nu se aplică", b.Vm.ManualSummary);

        m.Note = "Stația nu primește date din afară";
        Assert.Equal("", m.ReasonMissing);
        Assert.Equal((ManualAnswer.NotApplicable, OperatorIdentity.WhoNamed), (m.ToResult().Answer, m.ToResult().By));
        Assert.EndsWith("· 1 nu se aplică", b.Vm.ManualSummary);
        Assert.Equal((headline, level), (b.Vm.Result.Headline, b.Vm.Result.Level));
        Assert.DoesNotContain(b.Vm.CorrectiveActionItems, a => a.CheckId == "M04");

        m.Note = " ";
        Assert.DoesNotContain("nu se aplică", b.Vm.ManualSummary);
        m.Note = "sigiliu 12";
        m.IsYes = true;   // the box is a remark again and carries no name
        Assert.Equal("", m.Note);   // the reason is not taken as the remark (R19C-4)
        m.Note = "sigiliu 12";
        Assert.Equal(("Observație:", new ManualCheckResult("M04", ManualAnswer.Yes, "sigiliu 12")), (m.NoteLabel, m.ToResult()));
    }

    [Fact]
    public void A_NU_changed_to_Nu_se_aplica_takes_its_empty_measure_with_it()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        Q(b, "M04").IsNo = true;
        Assert.Contains(b.Vm.CorrectiveActionItems, a => a.CheckId == "M04");
        Q(b, "M04").IsNotApplicable = true;
        Q(b, "M04").Note = "motiv";
        Assert.DoesNotContain(b.Vm.CorrectiveActionItems, a => a.CheckId == "M04");
        Assert.False(b.Vm.CorrectiveActionsMissing.Length == 0);   // P01 still has no measure
    }

    [Fact]
    public void The_page_has_the_four_answers_and_a_label_before_the_box()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "LogAnalyzer.slnx"))) d = d.Parent;
        var page = XDocument.Load(Path.Combine(d.FullName, "LogAnalyzer.App", "Views", "StationControlView.xaml"));
        var answers = page.Descendants().Where(e => e.Name.LocalName == "RadioButton" && (string?)e.Attribute("GroupName") == "{Binding GroupName}").ToList();
        Assert.Equal(["Da", "NU", "Nu am putut verifica", "Nu se aplică"], answers.Select(e => (string?)e.Attribute("Content")));
        Assert.Equal("{Binding IsNotApplicable}", (string?)answers[3].Attribute("IsChecked"));
        var box = page.Descendants().Single(e => e.Name.LocalName == "TextBox" && ((string?)e.Attribute("Text"))?.StartsWith("{Binding Note,") == true);
        Assert.Equal("{Binding NoteLabel}", (string?)((XElement)box.PreviousNode!).Attribute("Text"));
        Assert.Contains(page.Descendants(), e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Text") == "{Binding ReasonMissing}");
    }
}
