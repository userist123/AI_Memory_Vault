using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Audit 2026-12-22: the notes drawer saves in the case, says why when it cannot, and never loses the text.</summary>
public sealed class AnalystNoteStoreTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() => _k.Dispose();

    [Fact]
    public void With_no_case_nothing_is_saved_and_no_status_is_made_up()
    {
        var started = "";
        var (saved, message) = AnalystNoteStore.Save(null, OperatorIdentity.Who, "ipoteza", ref started);
        Assert.False(saved);
        Assert.Contains("Textul rămâne aici", message);
        Assert.Equal("Niciun caz deschis", AnalystNoteStore.Describe(null));
    }

    [Fact]
    public void A_refused_write_is_reported_and_a_participant_s_note_is_stored_in_the_case()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var me = OperatorIdentity.Who;
        var started = "";

        var (saved, message) = AnalystNoteStore.Save(ws, me, "ipoteza", ref started);
        Assert.False(saved);
        Assert.Contains("nu participă la caz", message);
        Assert.Empty(new CaseWorkflow(ws).Load().Notes);
        Assert.Contains("flux de lucru nepornit", AnalystNoteStore.Describe(ws));

        Assert.True(new CaseWorkflow(ws).AddParticipant(me, me, CaseRole.Investigator).Ok);
        (saved, _) = AnalystNoteStore.Save(ws, me, "ipoteza", ref started);
        Assert.True(saved);
        Assert.Equal("ipoteza", Assert.Single(new CaseWorkflow(ws).Load().Notes).Text);
        Assert.Contains(ws.Info.CaseId, AnalystNoteStore.Describe(ws));
    }

    [Fact]
    public void A_note_started_in_another_case_is_not_saved_without_a_second_press()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var me = OperatorIdentity.Who;
        Assert.True(new CaseWorkflow(ws).AddParticipant(me, me, CaseRole.Investigator).Ok);
        var started = "CAZ-ALTUL";

        var (saved, message) = AnalystNoteStore.Save(ws, me, "ipoteza", ref started);
        Assert.False(saved);
        Assert.Contains("CAZ-ALTUL", message);
        Assert.Empty(new CaseWorkflow(ws).Load().Notes);
        Assert.True(AnalystNoteStore.Save(ws, me, "ipoteza", ref started).Saved);
    }
}
