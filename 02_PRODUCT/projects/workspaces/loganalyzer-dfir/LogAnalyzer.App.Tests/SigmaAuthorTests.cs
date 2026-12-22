using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class SigmaAuthorTests
{
    private static string Title(string author) => SigmaLite.Load(("r.yml",
            $"title: t\nlogsource: {{ product: windows, service: system }}\n{author}detection:\n  sel: {{ EventID: 1 }}\n  condition: sel\n"))
        .Detect([new TimelineEvent
        {
            Time = Timestamp.Unknown(), Source = "EventLog:System", EventId = "1", Host = "LAB-PC", EvidenceId = "EV-1", Locator = "1", Summary = "s",
            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        }]).Single().Title;

    [Fact]
    public void The_author_of_a_rule_is_said_with_the_match_cut_and_without_control_characters()
    {
        Assert.Equal("t", Title(""));
        Assert.Equal("t", Title("author: ~\n"));
        Assert.Equal("t (regula lui Ana, Dan)", Title("author: [Ana, Dan]\n"));
        Assert.Equal("t (regula lui Ana B)", Title("author: \"Ana\\u0007\\u202E\\nB\"\n"));
        Assert.Equal($"t (regula lui {new string('a', 200)}…)", Title($"author: {new string('a', 500)}\n"));
    }
}
