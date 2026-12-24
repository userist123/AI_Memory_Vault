using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15, T4-20 and T5-5: the window with every field speaks Romanian, and a double click on a finding of the case leads to its sheet on the page.</summary>
[Collection("Y2 event corpus")]
public sealed class DetailSheetNamesTests
{
    private const string Xml = """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Service Control Manager'/><EventID>7045</EventID><Level>4</Level>
        <EventRecordID>462501</EventRecordID><Channel>System</Channel><Computer>LAB-PC</Computer></System>
        <EventData><Data Name='ServiceName'>UpdateSvc</Data><Data Name='ImagePath'>C:\Temp\u.exe</Data><Data Name='param9'>x</Data><Data>loose</Data></EventData></Event>
        """;

    private static readonly ParsedEvent Service = new()
    {
        EventId = 7045, ProviderName = "Service Control Manager", Level = "Information", MachineName = "LAB-PC", TimeCreated = new DateTime(2026, 12, 20, 9, 15, 0, DateTimeKind.Utc),
        Message = "A service was installed.", PotentialCriticality = "Low", XmlData = Xml,
    };

    /// <summary>Outside the last group no field carries the name of the program or of Windows.</summary>
    private static void SpeaksRomanian(DetailSheet sheet)
    {
        Assert.NotEmpty(sheet.Shown);
        Assert.True(sheet.Shown.Count >= sheet.Fields.Count, "a field is lost");
        var groups = sheet.Shown.Select(f => f.Group).Distinct().ToList();
        if (groups.Contains(FieldNames.TechnicalGroup)) Assert.Equal(FieldNames.TechnicalGroup, groups[^1]);
        foreach (var f in sheet.Shown.Where(f => f.Group != FieldNames.TechnicalGroup))
            Assert.DoesNotMatch("(?<![A-Za-z])(?:[A-Z][a-z]+){2,}(?![A-Za-z])|^Event ID$|^(?:System|EventData|UserData|Severity|Title|Status|Message)$", f.Label + "\n" + f.Group);
    }

    [Fact]
    public void An_alert_names_its_fields_and_those_of_its_events_in_Romanian()
    {
        var sheet = DetailSheetBuilder.Build(new DetectedIssue { Title = "Serviciu nou", Severity = "High", Explanation = "De verificat.", MitreTechniqueId = "T1543.003", RelatedEvents = [Service] });
        SpeaksRomanian(sheet);
        Assert.Equal("Alertă", sheet.Kind);
        Assert.Contains(sheet.Shown, f => f is { Group: "Proprietăți", Label: "Severitate", Value: "Ridicată" });
        var related = Assert.Single(sheet.Shown, f => f.Group == "Evenimente legate");
        Assert.Equal("nr. 1", related.Label);
        Assert.Contains("ID eveniment: 7045", related.Value);
        Assert.Contains("Ora: 2026-12-20", related.Value);
        Assert.Contains("Gravitate posibilă: Scăzută", related.Value);
        Assert.Contains("Nivel: Informativ", related.Value);
        foreach (var english in new[] { "EventId", "TimeCreated", "PotentialCriticality", "ProviderName", "MachineName", "XmlData" }) Assert.DoesNotContain(english, related.Value);
        Assert.Equal("Proprietăți", sheet.Shown[0].Group);   // what the alert is stands before its events
        Assert.Contains(sheet.Shown, f => f is { Group: FieldNames.TechnicalGroup, Label: "Evenimente legate, nr. 1" } && f.Value.StartsWith("XmlData: <Event", StringComparison.Ordinal));

        var copied = sheet.ToPlainText();
        copied = copied[..copied.IndexOf("BRUT", StringComparison.Ordinal)];   // the raw form is the record itself
        Assert.Contains("EVENIMENTE LEGATE", copied);
        Assert.DoesNotContain("PotentialCriticality", copied);
    }

    [Fact]
    public void An_event_a_timeline_row_and_a_registry_row_name_their_fields_in_Romanian()
    {
        var ev = DetailSheetBuilder.Build(Service);
        SpeaksRomanian(ev);
        Assert.Contains(ev.Shown, f => f is { Group: "Datele evenimentului", Label: "Numele serviciului", Value: "UpdateSvc" });
        Assert.Contains(ev.Shown, f => f is { Group: "Antetul scris de Windows", Label: "Numărul înregistrării", Value: "462501" });
        Assert.Contains(ev.Shown, f => f is { Group: "Datele evenimentului", Label: "Valoare fără nume, a 1-a", Value: "loose" });
        Assert.Contains(ev.Shown, f => f is { Group: FieldNames.TechnicalGroup, Label: "param9" });

        SpeaksRomanian(DetailSheetBuilder.Build(new TimelineItem { Timestamp = Service.TimeCreated, Title = "t", Description = "d", Source = "Security", Severity = "High" }));
        var registry = DetailSheetBuilder.Build(new RegistryArtifact { KeyPath = @"HKLM\Software\X", ValueName = "Updater", ValueData = @"C:\Temp\u.exe", SuspicionLevel = "High", LastWriteTime = Service.TimeCreated });
        SpeaksRomanian(registry);
        Assert.Contains(registry.Shown, f => f is { Label: "Nivel de suspiciune", Value: "Ridicat" });

        var row = DetailSheetBuilder.Build(new TimelineEvent { Time = Timestamp.Unknown(), Source = "EventLog:Security", EvidenceId = "E1", EventId = "4624", User = "user", Summary = "s" });
        SpeaksRomanian(row);
        Assert.Equal("Eveniment din cronologia cazului", row.Kind);
        Assert.Contains(row.Shown, f => f is { Label: "ID eveniment", Value: "4624" });
    }

    [Fact]
    public void A_password_stays_hidden_under_the_new_names()
    {
        var command = new ParsedEvent { EventId = 4688, ProviderName = "Security", Message = "net user user Parola-Lunga-77 /add", TimeCreated = Service.TimeCreated };
        var sheet = DetailSheetBuilder.Build(new DetectedIssue { Title = "Cont nou", RelatedEvents = [command] });
        Assert.DoesNotContain("Parola-Lunga-77", sheet.ToPlainText());
        Assert.DoesNotContain(sheet.Shown, f => f.Value.Contains("Parola-Lunga-77", StringComparison.Ordinal));
        Assert.Contains(sheet.Shown, f => f.Group == "Evenimente legate" && f.Value.Contains(SecretMask.Hidden, StringComparison.Ordinal));

        var registry = DetailSheetBuilder.Build(new RegistryArtifact { KeyPath = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", ValueName = "DefaultPassword", ValueData = "Parola-Lunga-77" });
        Assert.DoesNotContain("Parola-Lunga-77", registry.ToPlainText());
    }

    [Fact]
    public void The_window_shows_the_Romanian_names()
    {
        var window = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "GenericDetailWindow.xaml"));
        Assert.Contains("Header=\"Câmp\" Binding=\"{Binding Label}\"", window);
        Assert.Contains("Header=\"Secțiune\" Binding=\"{Binding Group}\"", window);
        Assert.Contains("FieldsGrid.ItemsSource = _sheet.Shown;", File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "GenericDetailWindow.xaml.cs")));
    }

    [Fact]
    public void A_double_click_on_a_finding_chooses_it_and_opens_the_section_with_its_sheet()
    {
        var page = new InvestigationViewModel();
        var finding = new Finding { FindingId = "F-1", RuleId = "R-1", Title = "Fișier copiat pe un stick", Description = "Un fișier a ajuns pe un stick." };
        page.ShowSheetOf(finding);
        Assert.Same(finding, page.SelectedFinding);
        Assert.NotNull(page.SelectedCard);
        Assert.True(page.IsFindingsSelected);

        var app = File.ReadAllText(Path.Combine(AppSource.Dir(), "App.xaml.cs"));
        app = app[app.IndexOf("void OnGridRowDoubleClick(", StringComparison.Ordinal)..];
        app = app[..app.IndexOf("\n        }", StringComparison.Ordinal)];
        Assert.True(app.IndexOf("page.ShowSheetOf(finding)", StringComparison.Ordinal) is > 0 and var sheet && sheet < app.IndexOf("GenericDetailWindow.ShowFor(item)", StringComparison.Ordinal));

        var view = CaseTableLayoutTests.Page();
        foreach (var name in new[] { "Constatări", "Constatări de tip secvență", "Constatări de integritate air-gap" })
            Assert.Equal("Findings_KeyDown", CaseTableLayoutTests.Of(view.Descendants().Single(e => e.Name.LocalName == "DataGrid" && CaseTableLayoutTests.Of(e, "AutomationProperties.Name") == name), "PreviewKeyDown"));
        var under = CaseTableLayoutTests.Named(view, "FindingSheet");
        Assert.Equal("True", CaseTableLayoutTests.Of(under, "Focusable"));
        Assert.Contains(under.Descendants(), e => e.Name.LocalName == "FindingCard");
    }
}
