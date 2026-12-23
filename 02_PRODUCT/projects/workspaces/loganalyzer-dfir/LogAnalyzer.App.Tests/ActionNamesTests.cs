using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T9-23: one thing has one name. The pages are read as XML; another name is allowed only where the list below still holds it.</summary>
public sealed class ActionNamesTests
{
    private static readonly Dictionary<string, string> OtherNames = new(StringComparer.Ordinal)
    {
        ["Verificator"] = ActionNames.Inspector, ["Verificator:"] = ActionNames.Inspector,
        ["Fă controlul stației"] = ActionNames.StartControl, ["Rulează controlul"] = ActionNames.StartControl,
        ["Raport pentru proces-verbal (PDF)"] = ActionNames.ControlReportPdf, ["Salvează raportul (PDF)"] = ActionNames.ControlReportPdf,
        ["Semnează ca ofițer"] = ActionNames.OfficerSign,
        ["Folder caz"] = ActionNames.OpenCaseFolder, ["Deschide dosarul cazului"] = ActionNames.OpenCaseFolder,
        ["Folder rapoarte"] = ActionNames.OpenReportsFolder,
        ["Închidere caz"] = ActionNames.RegisterPrints,
    };

    /// <summary>Words that are the wrong name only on one page: on Acasă „Deschide raportul” saves and opens the report of the control.</summary>
    private static readonly Dictionary<string, string> OtherNamesOnOnePage = new(StringComparer.Ordinal)
    {
        ["HomeView.xaml|Deschide raportul"] = ActionNames.ControlReportPdf,
    };

    /// <summary>Still to be renamed, "page|words". This list only gets shorter: remove the line together with the rename.</summary>
    private static readonly string[] ToBeEmptied =
    [
        "HomeView.xaml|Fă controlul stației",
        "HomeView.xaml|Semnează ca ofițer",
        "HomeView.xaml|Deschide raportul",
        "StationControlView.xaml|Verificator",
        "StationControlView.xaml|Verificator:",
        "StationControlView.xaml|Raport pentru proces-verbal (PDF)",
        "StationControlView.xaml|Rulează controlul",
        "StationControlView.xaml|Salvează raportul (PDF)",
        "StationControlView.xaml|Folder rapoarte",
        "InvestigationView.xaml|Folder caz",
        "ChainOfCustodyView.xaml|Deschide dosarul cazului",
    ];

    private static string App([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "LogAnalyzer.App");

    [Fact]
    public void No_page_adds_another_name_for_an_action_that_has_one()
    {
        var pages = Directory.GetFiles(Path.Combine(App(), "Views"), "*.xaml", SearchOption.AllDirectories)
                             .Concat(Directory.GetFiles(App(), "MainWindow*.xaml")).ToList();
        Assert.NotEmpty(pages);
        var found = pages.SelectMany(p => XDocument.Load(p).Descendants().SelectMany(e => e.Attributes())
                .Where(a => a.Name.LocalName is "Content" or "Text" or "Header" or "AutomationProperties.Name")
                .Select(a => Path.GetFileName(p) + "|" + a.Value.Replace("_", ""))
                .Where(f => OtherNames.ContainsKey(f[(f.IndexOf('|') + 1)..]) || OtherNamesOnOnePage.ContainsKey(f)))
            .Distinct().ToList();
        var added = found.Except(ToBeEmptied).Select(f => f + " -> " + (OtherNamesOnOnePage.TryGetValue(f, out var name) ? name : OtherNames[f[(f.IndexOf('|') + 1)..]])).ToList();
        Assert.True(added.Count == 0, "Alt nume pentru o acțiune care are deja unul: " + string.Join("; ", added));
    }
}
