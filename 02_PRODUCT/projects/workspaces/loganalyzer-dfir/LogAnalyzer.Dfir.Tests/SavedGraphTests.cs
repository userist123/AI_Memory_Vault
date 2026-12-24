using System.Text.Json;
using LogAnalyzer.Dfir.Graph;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A reopened case had no links between events („Graful nu a fost construit”), although the graph of its analysis is in the case (2026-12-23).</summary>
public sealed class SavedGraphTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_graph_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    [Fact]
    public void A_case_opened_again_shows_the_links_of_its_analysis()
    {
        var made = DemoPackage.Write(_dir);
        Assert.NotEmpty(made.Graph!.Relationships);
        var again = CaseLoader.Open(made.Case.Root).Case!.Result.Graph;
        Assert.NotNull(again);
        Assert.Equal(made.Graph.Snapshot("caz").Json, again.Snapshot("caz").Json);
        Assert.Equal(GraphExplorer.Search(made.Graph, ""), GraphExplorer.Search(again, ""));
        foreach (var e in made.Graph.Entities) Assert.Equal(GraphExplorer.EdgesOf(made.Graph, e.Id), GraphExplorer.EdgesOf(again, e.Id));
        // T14-3: the page said that the station „a deschis” the file of a shortcut, at the last write of that file
        var shortcuts = again.Entities.SelectMany(e => GraphExplorer.EdgesOf(again, e.Id)).Where(r => r.Support.EndsWith("MS-SHLLINK", StringComparison.Ordinal)).ToList();
        Assert.Contains(shortcuts, r => r.Relation == "are o scurtătură spre");
        Assert.All(shortcuts, r => { Assert.NotEqual("a deschis", r.Relation); Assert.Equal("", r.TimeUtc); Assert.Contains("ultima modificare a fișierului țintă", r.Reason); });
    }

    /// <summary>T14-3: a case analysed before 23.12.2026 keeps the old links in its graph.json; the page tells them right.</summary>
    [Fact]
    public void A_shortcut_saved_as_an_opening_is_told_right()
    {
        var at = Timestamp.FromUtc(new DateTime(2026, 11, 9, 8, 43, 0, DateTimeKind.Utc), "", "test");
        var old = new EvidenceGraph();
        Entity host = old.Add("Host", "STATIE"), file = old.Add("File", @"E:\Situatie_lunara.pdf.exe"), finding = old.Add("Finding", "F-0001", "T (R)");
        old.LinkStored(host, RelationType.Opened, file, at, "EV-1", "MS-SHLLINK", reason: "shortcut din Recent");
        old.LinkStored(host, RelationType.Opened, file, at, "EV-2", "offset 0x40", reason: "element din Jump List");
        old.LinkStored(host, RelationType.Opened, file, at, "EV-3", "DestList entry 1 / stream 1", reason: "element din Jump List");
        old.LinkStored(file, RelationType.Supports, finding, at, "EV-1", "MS-SHLLINK", reason: "urmă pe stick");
        var rows = GraphExplorer.EdgesOf(Read(old.Snapshot("caz").Json)!, file.Id);
        Assert.Equal(4, rows.Count);
        var opened = Assert.Single(rows, r => r.Relation == "a deschis");
        Assert.Equal(("EV-3 · DestList entry 1 / stream 1", "2026-11-09T08:43:00.000Z"), (opened.Support, opened.TimeUtc));
        Assert.All(rows.Where(r => r != opened), r => { Assert.Equal("", r.TimeUtc); Assert.Contains("ultima modificare a fișierului țintă", r.Reason); });
        Assert.Equal(2, rows.Count(r => r.Relation == "are o scurtătură spre" && r.Reason.StartsWith("scurtătură", StringComparison.Ordinal)));
        Assert.StartsWith("urmă pe stick; ", Assert.Single(rows, r => r.Relation == "susține").Reason);
        Assert.Equal("are o scurtătură spre", GraphExplorer.PathBetween(Read(old.Snapshot("caz").Json)!, host.Id, file.Id).Single().Relation);
    }

    private static string Small()
    {
        var g = new EvidenceGraph();
        var host = g.Add("Host", "STATIE");
        g.LinkStored(host, RelationType.ConnectedTo, g.Add("IpAddress", "10.0.0.5"), Timestamp.Unknown(), "EV-1", "rec=1", reason: "flux");
        g.Link(host, RelationType.Executed, g.Add("File", @"C:\Temp\x.exe", "x"), null, derivation: "R F-0001", classification: Classification.BenignKnown, confidence: Confidence.Low);
        return g.Snapshot("caz").Json;
    }

    private EvidenceGraph? Read(string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "graph.json"), text);
        return SavedGraph.Read(Path.Combine(_dir, "graph.json"));
    }

    [Fact]
    public void What_was_written_is_read_back_and_a_missing_file_is_no_graph()
    {
        Assert.Equal(Small(), Read(Small())!.Snapshot("caz").Json);
        Assert.Null(SavedGraph.Read(Path.Combine(_dir, "lipsa.json")));
    }

    [Theory]
    [InlineData("\"2.0\"", "\"9.0\"")]
    [InlineData("\"CONNECTED_TO\"", "\"FLEW\"")]
    [InlineData("\"DIRECT\"", "\"SURE\"")]
    [InlineData("\"HIGH\"", "null")]
    [InlineData("\"EV-1\"", "\"\"")]                       // neither evidence nor a derivation
    [InlineData("\"Id\": \"Host:statie\"", "\"Id\": \"Host:alta\"")]
    [InlineData("\"TargetEntity\": \"IpAddress:10.0.0.5\"", "\"TargetEntity\": \"IpAddress:10.0.0.6\"")]
    [InlineData("\"TimeUtc\": \"\"", "\"TimeUtc\": \"ieri\"")]
    [InlineData("\"Entities\": [", "\"Altele\": [")]
    [InlineData("\"Entities\": [", "\"Entities\": [ null,")]
    [InlineData("{", "")]
    public void A_damaged_file_is_refused_never_half_a_graph(string was, string now)
    {
        var text = Small();
        int at = text.IndexOf(was, StringComparison.Ordinal);
        Assert.True(at >= 0, was);
        text = text[..at] + now + text[(at + was.Length)..];
        Assert.True(Record.Exception(() => Read(text)) is JsonException or InvalidDataException);
    }
}
