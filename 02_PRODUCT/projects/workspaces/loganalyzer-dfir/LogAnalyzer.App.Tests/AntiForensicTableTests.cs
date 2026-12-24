using System;
using System.Globalization;
using System.IO;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Ascunderea sau ștergerea urmelor”: the technique first, the result in Romanian, no column that stands empty (T9-3).</summary>
public class AntiForensicTableTests
{
    [Fact]
    public void The_table_shows_the_romanian_result_with_the_technique_first()
    {
        var xaml = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Views/InvestigationView.xaml"));
        var table = xaml[xaml.IndexOf("Verificări anti-forensics", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("</DataGrid>", StringComparison.Ordinal)];
        Assert.StartsWith("<DataGridTextColumn Header=\"Tehnică\"", table[table.IndexOf("<DataGridTextColumn ", StringComparison.Ordinal)..]);
        Assert.Contains("Binding=\"{Binding ResultRomanian}\"", table);
        Assert.DoesNotContain("{Binding ResultText}", table);
        Assert.DoesNotContain("{Binding Plain}", table);
        Assert.Contains("Value=\"" + new AntiForensicCheck("AF00", "t", "a", AntiForensicResult.Detected, "r", Array.Empty<EvidenceRef>()).ResultRomanian + "\"", table);
    }

    [Fact]
    public void The_plain_sentence_is_kept_in_front_of_the_reason()
    {
        var check = new AntiForensicCheck("AF00", "t", "a", AntiForensicResult.Detected, "Motivul.", Array.Empty<EvidenceRef>());
        string Said(AntiForensicCheck c) => (string)AntiForensicReasonConverter.Instance.Convert(c, typeof(string), null, CultureInfo.InvariantCulture);
        Assert.Equal("Motivul.", Said(check));
        Assert.Equal("S-a șters jurnalul. Motivul.", Said(check with { Plain = "S-a șters jurnalul." }));
    }
}
