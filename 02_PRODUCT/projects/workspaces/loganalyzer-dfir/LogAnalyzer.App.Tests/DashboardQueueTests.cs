using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T4-7, T5-25: the queue of alerts says what happened and starts with the gravest.</summary>
public class DashboardQueueTests
{
    [Fact]
    public void An_alert_from_files_says_what_happened_once()
    {
        var issue = new DetectedIssue { Title = "Titlu", Explanation = "S-a șters jurnalul. Verificați cine avea dreptul." };
        Assert.Equal("S-a șters jurnalul.", issue.Happened);
        Assert.Equal("Verificați cine avea dreptul.", issue.Procedure);

        var one = new DetectedIssue { Title = "Titlu", Explanation = "A pornit setup.exe din profil" };
        Assert.Equal("A pornit setup.exe din profil", one.Happened);
        Assert.DoesNotContain("setup.exe", one.Procedure);

        var plain = new DetectedIssue { Plain = "Cineva a șters jurnalul", Explanation = "Detalii. Pași." };
        Assert.Equal(("Cineva a șters jurnalul", "Detalii. Pași."), (plain.Happened, plain.Procedure));
        Assert.Equal("Titlu", new DetectedIssue { Title = "Titlu" }.Happened);
    }

    [Fact]
    public void The_gravest_comes_first_then_the_earliest()
    {
        var at = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
        var list = new[]
        {
            ("info", "Info", at), ("low", "Low", at), ("high-late", "High", at.AddHours(1)), ("high-undated", "High", default(DateTime)),
            ("critical", "Critical", at.AddHours(2)), ("medium", "Medium", at), ("high-early", "High", at),
        }.Select(x => new DetectedIssue { Title = x.Item1, Severity = x.Item2, CreatedAt = x.Item3 });

        // the order the view is given (a view needs a Dispatcher, which this machine does not have)
        object By(DetectedIssue issue, int key) => typeof(DetectedIssue).GetProperty(MainViewModel.IssueOrder[key].PropertyName)!.GetValue(issue)!;
        Assert.Equal(ListSortDirection.Descending, MainViewModel.IssueOrder[0].Direction);
        Assert.Equal(ListSortDirection.Ascending, MainViewModel.IssueOrder[1].Direction);
        Assert.Equal(["critical", "high-early", "high-late", "high-undated", "medium", "low", "info"],
            list.OrderByDescending(i => By(i, 0)).ThenBy(i => By(i, 1)).Select(i => i.Title));
    }

    [Fact]
    public void The_queue_binds_what_the_alert_says()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LogAnalyzer.slnx"))) folder = folder.Parent;
        var xaml = File.ReadAllText(Path.Combine(folder!.FullName, "LogAnalyzer.App", "Views", "DashboardView.xaml"));
        foreach (var binding in new[] { "{Binding Happened, Mode=OneWay}", "{Binding Procedure, Mode=OneWay}", "SortMemberPath=\"SeverityRank\"" })
            Assert.Contains(binding, xaml);
    }
}
