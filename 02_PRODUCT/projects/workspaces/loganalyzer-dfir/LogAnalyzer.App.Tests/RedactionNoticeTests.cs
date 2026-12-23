using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;
namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15: who ticks the boxes of a masked export reads there what no mask reaches, for the timeline as for the report, and sees in the preview the thing that is changed.</summary>
[Collection("CollectAllState")]
public sealed class RedactionNoticeTests : IDisposable
{
    private readonly GapsTestKit _k = new();

    public void Dispose()
    {
        CaseClock.ShowCase(null);
        CollectAllState.Instance.Clear();
        _k.Dispose();
    }

    private LoadedCase CaseIn(string id)
    {
        var ws = CaseWorkspace.Create(Path.Combine(_k.Dir, id), new CaseInfo { CaseId = id, Name = id, CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), Timezone = "UTC", Scope = GapsTestKit.Scope() });
        return CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!;
    }

    [Fact]
    public async Task What_the_mask_does_not_reach_is_said_under_the_boxes_and_the_preview_shows_the_change()
    {
        var vm = new InvestigationViewModel();
        Assert.Equal(RedactionPolicy.NotSeen, vm.RedactionPreviewLine);
        var loaded = CaseIn("CASE-PC01-20261222-101500");
        loaded.Result.Timeline.Add(GapsTestKit.Ev("EventLog:Security", 1, "4625", user: "maria.popescu"));
        loaded.Result.Findings.Add(new Finding
        {
            FindingId = "F-1", RuleId = "R-1", Title = "Fișiere copiate pe un suport amovibil după program", Severity = Severity.High, User = "maria.popescu", FirstSeenUtc = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            Description = "Au fost copiate mai multe documente din folderul de lucru al compartimentului, iar contul folosit a fost maria.popescu.",
        });
        vm.ShowLoaded(loaded);
        Assert.Equal(RedactionPolicy.NotSeen, vm.RedactionPreviewLine);
        await vm.PreviewRedactionCommand.ExecuteAsync(null);
        Assert.StartsWith("Previzualizare", vm.RedactionPreviewLine);
        Assert.EndsWith(RedactionPolicy.NotSeen, vm.RedactionPreviewLine);
        var row = vm.RedactionPreviewRows.Single(r => r.Where.Contains("F-1"));
        Assert.InRange(row.Before.IndexOf("maria.popescu", StringComparison.Ordinal), 1, 40);
        Assert.InRange(row.After.IndexOf("Utilizator-", StringComparison.Ordinal), 1, 40);
        vm.ShowLoaded(CaseIn("C-2"));                       // another case on the page: the preview of the first one is gone, the sentence is not
        Assert.Empty(vm.RedactionPreviewRows);
        Assert.Equal(RedactionPolicy.NotSeen, vm.RedactionPreviewLine);
    }
}
