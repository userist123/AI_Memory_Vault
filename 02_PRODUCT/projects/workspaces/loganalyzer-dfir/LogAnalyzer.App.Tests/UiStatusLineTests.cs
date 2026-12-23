using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T4-13: the sentence of a filter in the bottom bar leaves with its page and with its filter.</summary>
public class UiStatusLineTests
{
    [Theory]
    [InlineData(MainViewModel.SearchedEventsLineStart + "AnyDesk”; celelalte filtre ale ei au fost scoase.", true, true)]
    [InlineData(MainViewModel.FiltersResetLine, true, true)]
    [InlineData(MainViewModel.FiltersResetLine, false, false)]   // a filter changed on the same page: the reset was still done
    [InlineData("Se salvează raportul.", true, false)]
    public void A_sentence_on_a_filter_goes_and_any_other_stays(string line, bool pageChanged, bool gone)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        vm.StatusMessage = line;
        typeof(MainViewModel).GetMethod("ForgetFilterLine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [5, pageChanged]);
        Assert.Equal(gone ? MainViewModel.IdleLineElsewhere : line, vm.StatusMessage);
    }

    /// <summary>T11-9: after an analysis the bar said „Nicio analiză în această sesiune” as soon as a filter was taken away.</summary>
    [Fact]
    public void After_a_filter_the_bar_says_again_what_the_last_analysis_said()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        const string analysis = "Analiza s-a terminat: scor de risc 30 din 100.";
        typeof(MainViewModel).GetField("_lastAnalysisLine", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, analysis);
        vm.StatusMessage = MainViewModel.SearchedEventsLineStart + "AnyDesk”; celelalte filtre ale ei au fost scoase.";
        typeof(MainViewModel).GetMethod("ForgetFilterLine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [1, false]);     // the filter was taken away on the page
        Assert.Equal(analysis, vm.StatusMessage);
    }

    [Fact]
    public void The_sentences_the_bar_forgets_are_the_ones_the_window_writes()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LogAnalyzer.slnx"))) folder = folder.Parent;
        var search = File.ReadAllText(Path.Combine(folder!.FullName, "LogAnalyzer.App", "ViewModels", "MainViewModel.Search.cs"));
        Assert.Contains("StatusMessage = $\"" + MainViewModel.SearchedEventsLineStart, search);
    }
}
