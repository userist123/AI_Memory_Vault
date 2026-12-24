using System.IO;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What the control reads from the organisation's own files: a file held open or damaged is listed as unread, never read as empty.</summary>
public sealed class ControlInputsStateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-inputs-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_locked_profile_and_registers_are_listed_and_the_transfer_register_is_not_taken_as_empty()
    {
        var profile = Path.Combine(_dir, "profile.json");
        var updates = Path.Combine(_dir, "updates.json");
        var transfers = Path.Combine(_dir, "transfers.json");
        File.WriteAllText(profile, "{}");
        File.WriteAllText(transfers, "{ damaged");
        File.WriteAllText(updates, "{}");
        using var p = new FileStream(profile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var u = new FileStream(updates, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var inputs = StationControlViewModel.ControlInputs(new ProfileProvider(profile), updates, transfers);

        Assert.Equal([UnreadControlInputs.Profile, UnreadControlInputs.Updates, UnreadControlInputs.Transfers], inputs.Unread.Select(x => x.Name));
        Assert.Null(inputs.Transfers);
        Assert.Null(inputs.Profile);
    }

    [Fact]
    public void Missing_files_are_not_unread_ones()
    {
        var inputs = StationControlViewModel.ControlInputs(new ProfileProvider(Path.Combine(_dir, "no.json")), Path.Combine(_dir, "u.json"), Path.Combine(_dir, "t.json"));
        Assert.Empty(inputs.Unread);
        Assert.Empty(inputs.Folders);
    }
}
