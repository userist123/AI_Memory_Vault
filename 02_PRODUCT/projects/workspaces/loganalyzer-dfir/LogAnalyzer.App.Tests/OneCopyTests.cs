using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T1, finding 1: a second copy on the same Windows account emptied the working database and filled it with its own file, and the first one showed those rows under the name of its case.
/// One copy works in a data folder; another start brings it to the front, or says why it cannot, and nobody is ever locked out for good.
/// </summary>
public sealed class OneCopyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "la-one-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _said = [];
    private readonly List<FileStream> _held = [];
    private int _waited;
    private Action _whileWaiting = () => { };

    public void Dispose()
    {
        foreach (var file in _held) file.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private bool Start(OneCopy.Other found = OneCopy.Other.NotShown, string? folder = null) =>
        OneCopy.Take(folder ?? _folder, () => found, _said.Add, ms => { _waited += ms; _whileWaiting(); }, _held.Add);

    [Fact]
    public void The_second_start_ends_without_a_word_when_the_first_one_is_in_front()
    {
        Assert.True(Start());
        Assert.False(Start(OneCopy.Other.Shown));
        Assert.Empty(_said);
        Assert.Single(_held);                                              // the second one holds nothing
    }

    [Fact]
    public void Another_edition_on_the_same_account_is_refused_and_named()
    {
        Assert.True(Start());
        Assert.False(Start(OneCopy.Other.OtherEditionShown));
        Assert.Contains("altă ediție LogAnalyzer, care folosește aceeași bază de lucru", Assert.Single(_said));
    }

    [Fact]
    public void A_copy_whose_window_is_not_found_is_told_once_and_after_a_wait_with_what_to_do()
    {
        Assert.True(Start());
        Assert.False(Start());
        Assert.InRange(_waited, 10_000, 15_000);                           // a copy that was just closed has ten seconds to end (LockedScreen.EndNow)
        var said = Assert.Single(_said);
        Assert.Contains("nu a putut fi adusă în față", said);
        Assert.Contains("Managerul de activități", said);
    }

    [Fact]
    public void A_start_right_after_the_first_one_was_closed_waits_for_it_and_goes_on()
    {
        Assert.True(Start());
        _whileWaiting = () => { if (_waited >= 1000) _held[0].Dispose(); };
        Assert.True(Start());
        Assert.Empty(_said);
        Assert.Equal(2, _held.Count);
    }

    [Fact]
    public void A_window_that_was_just_closing_does_not_end_the_new_start()
    {
        Assert.True(Start());
        _whileWaiting = _held[0].Dispose;
        Assert.True(Start(OneCopy.Other.Shown));
        Assert.Empty(_said);
    }

    [Fact]
    public void What_a_crash_leaves_behind_locks_nobody_out()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, OneCopy.FileName), "");     // the file of a copy that is gone
        Assert.True(Start());
        Assert.Equal(0, _waited);
        var other = Path.Combine(_folder, "alt cont");
        Assert.True(Start(folder: other));                                 // another data folder is another account
        var notAFolder = Path.Combine(_folder, "fișier");
        File.WriteAllText(notAFolder, "");
        Assert.True(Start(folder: notAFolder));                            // no mark can be made there: the database says what is wrong
        Assert.Empty(_said);
    }

    [Fact]
    public void The_start_asks_after_the_command_line_runs_and_before_it_touches_anything()
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "App.xaml.cs"));
        int start = code.IndexOf("protected override void OnStartup(", StringComparison.Ordinal);
        int At(string call) => code.IndexOf(call, start, StringComparison.Ordinal) is > 0 and var i ? i : throw new Xunit.Sdk.XunitException(call + " is not there");
        int asked = At("if (!OneCopy.Take()) Environment.Exit(0);");
        Assert.True(At("SelfTest.Execute(") < asked);                      // --self-test runs beside a copy that works
        Assert.True(At("if (HeadlessStartupExit != 0)") < asked);
        foreach (var later in new[] { "StartupLog.EnsureDirectory()", "reset: true", "DataRootStartup.Run(", "StartupDatabase.Open(", "SignInBeforeMainWindow(" }) Assert.True(asked < At(later), later);
        Assert.DoesNotMatch(new Regex(@"Process\.Start\("), code);         // nothing here starts the application again; whoever adds it must let go of the mark first
    }
}
