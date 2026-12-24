using System.Linq;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T15-2, T15-3, T15-5..T15-7: the question of a transfer taller than the screen, a success out of sight, cut names, a star and a notice.</summary>
public sealed class SmallScreenK9Tests
{
    [Fact]
    public void The_question_of_a_transfer_names_three_short_files_and_a_short_remark()
    {
        var names = Enumerable.Range(1, 10).Select(i => $"fisier{i:00}-" + new string('a', 150) + ".docx").ToArray();
        var text = TransferViewModel.Confirmation(new TransferRow { RegistrationNumber = "TR-1", Content = string.Join("; ", names), Notes = new string('o', 400) });

        Assert.Contains("fisier03-", text);
        Assert.DoesNotContain("fisier04-", text);
        Assert.Contains("… și încă 7 fișiere", text);
        Assert.Contains("Observații: " + new string('o', 119) + "…\n", text + "\n");
        Assert.DoesNotContain(new string('a', 60), text);
        var two = TransferViewModel.Confirmation(new TransferRow { Content = "a.txt; b.txt", Notes = "urgent" });
        Assert.Contains("Fișiere: a.txt; b.txt\nObservații: urgent\n", two);
    }

    [Fact]
    public void Success_is_said_beside_the_buttons()
    {
        var transfer = SmallScreenPagesTests.Source("Views", "TransferRegisterView.xaml");
        int refusal = transfer.IndexOf("{Binding RegisterRefusal}"), done = transfer.IndexOf("Text=\"{Binding RegisterDone}\"");
        Assert.True(refusal > 0 && done > refusal && done < transfer.IndexOf("{Binding Status}"));
        Assert.Contains("RegisterDone = Status;", SmallScreenPagesTests.Source("ViewModels", "TransferViewModel.cs"));
        var profile = SmallScreenPagesTests.Source("Views", "ProcedureProfileView.xaml");
        Assert.True(profile.IndexOf("Text=\"{Binding Status}\"") < profile.IndexOf("{x:Static vmx:ProcedureProfileViewModel.StationLevelChoices}"));
    }

    [Fact]
    public void The_entity_the_witness_and_the_notice_can_be_read()
    {
        Assert.Contains("Text=\"Martor (regula celor patru ochi) *\" TextWrapping=\"Wrap\"", SmallScreenPagesTests.Source("Views", "TransferRegisterView.xaml"));
        var graph = SmallScreenPagesTests.Source("Views", "InvestigationView.xaml");
        var before = graph[..graph.IndexOf("AutomationProperties.Name=\"Entități din graf\"")];
        Assert.Contains("<ColumnDefinition Width=\"4*\"/>", before[before.LastIndexOf("<Grid.ColumnDefinitions>")..]);
        Assert.Contains("<Setter Property=\"IsTabStop\" Value=\"True\"/>", SmallScreenPagesTests.Source("Views", "SignInWindow.xaml"));
    }
}
