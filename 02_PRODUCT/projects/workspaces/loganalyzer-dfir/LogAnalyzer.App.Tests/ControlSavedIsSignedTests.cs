using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What is saved is what is signed: nothing changed after saving passes as the saved (or signed) report (review R10a 3-5).</summary>
[Collection("LicenseGate")]
public sealed class ControlSavedIsSignedTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-saved-" + Guid.NewGuid().ToString("N"));

    public ControlSavedIsSignedTests()
    {
        Directory.CreateDirectory(_dir);
        LicenseGate.Configure(null);
    }

    public void Dispose()
    {
        StationControlViewModel.ReportHeaderPath = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static object? Field(StationControlViewModel vm, string name) => typeof(StationControlViewModel).GetField(name, Private)!.GetValue(vm);
    private static void Set(StationControlViewModel vm, string name, object? value) => typeof(StationControlViewModel).GetField(name, Private)!.SetValue(vm, value);
    private static string? Saved(StationControlViewModel vm) => (string?)Field(vm, "_lastReportPdf");

    private static StationControlViewModel Saved()
    {
        var vm = new StationControlViewModel();
        Set(vm, "_lastReportPdf", "Raport_control_LAB-PC.pdf");
        vm.SavedReportInfo = "Raportul a fost salvat.";
        vm.OfficerStatus = "Raport semnat de ofițerul de securitate X.";
        vm.OfficerInfo = "Raportul semnat: x.pdf";
        return vm;
    }

    private static void AssertOutdated(StationControlViewModel vm, string what)
    {
        Assert.True(Saved(vm) is null, what + ": the old PDF is still the one to sign");
        Assert.StartsWith("ATENȚIE", vm.SavedReportInfo);
        Assert.DoesNotContain("Raport semnat de", vm.OfficerStatus);
        Assert.Equal("", vm.OfficerInfo);
        Assert.Contains("s-a schimbat după salvarea raportului", vm.Status);
    }

    /// <summary>Every observable property named where the report is built must invalidate the saved one: a new printed field fails here until it does.</summary>
    [Fact]
    public void Every_observable_property_the_report_is_built_from_outdates_the_saved_one()
    {
        var source = File.ReadAllText(Path.Combine(Repo(), "LogAnalyzer.App", "ViewModels", "StationControlViewModel.cs"));
        var built = Regex.Match(source, @"= SaveReportFiles\([^\n]*").Value + Regex.Match(source, @"ControlReportHeader\.From\([^\n]*").Value;
        var names = typeof(StationControlViewModel).GetProperties().Where(p => p.CanWrite && Regex.IsMatch(built, $@"(?<![.\w]){p.Name}\b")).ToList();
        Assert.Superset(new HashSet<string> { "Inspector", "Notes", "InspectorFunction", "RegistrationNumber", "MarkingLevel", "Result" }, names.Select(p => p.Name).ToHashSet());
        foreach (var p in names)
        {
            var vm = Saved();
            object value = p.PropertyType == typeof(string) ? "altceva"
                : p.PropertyType == typeof(ControlResultScreen) ? ControlResultScreen.Build(Report(), [])
                : throw new InvalidOperationException("add a sample value for " + p.Name);
            p.SetValue(vm, value);
            AssertOutdated(vm, p.Name);
        }
    }

    [Fact]
    public void A_manual_answer_or_its_note_outdates_the_saved_report()
    {
        var answer = Saved();
        answer.ManualItems[0].Answer = ManualAnswer.Yes;
        AssertOutdated(answer, "answer");
        var note = Saved();
        note.ManualItems[0].Note = "sigiliu 12";
        AssertOutdated(note, "note");
    }

    private static ControlReport Report()
    {
        var at = DateTimeOffset.UtcNow;
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30) } };
        r.Checks.Add(new ControlCheck("P01", "Parole", "Lungimea parolei", ControlStatus.Neconform, "prea scurtă", [], ""));
        return r;
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App", "ViewModels"))) d = d.Parent;
        return d!.FullName;
    }

    private static void Finish(StationControlViewModel vm)
    {
        Set(vm, "_report", Report());
        typeof(StationControlViewModel).GetMethod("RebuildCorrectiveActions", Private)!.Invoke(vm, null);
        foreach (var a in vm.CorrectiveActionItems) { a.Measure = "m"; a.Responsible = "responsabil"; a.Deadline = "31.12.2099"; }
    }

    /// <summary>The whole life of one control: save, sign, change, save again, sign again, new control.</summary>
    [Fact]
    public void One_control_from_the_first_save_to_the_next_control()
    {
        var header = Path.Combine(_dir, "report_header.json");
        StationControlViewModel.ReportHeaderPath = header;
        ReportHeaderProfile.Save(new ReportHeaderProfile { Unit = "U.M. 01234", InspectorFunction = "ofițer" }, header);
        var ws = CaseWorkspace.Create(Path.Combine(_dir, "case"), new CaseInfo { CaseId = "CASE-CTRL", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow,
            Scope = new CaseScope { Purpose = "test", PeriodFromUtc = DateTimeOffset.UtcNow.AddDays(-30), PeriodToUtc = DateTimeOffset.UtcNow, SystemsInScope = ["LAB-PC"], Approver = "approver-1",
                                    LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified } });
        var vm = new StationControlViewModel { ReportCase = () => ws };
        var printed = new List<string>();   // what the last save was asked to print
        int version = 0;
        vm.SaveReportFiles = (_, _, inspector, notes, head, _, _, _, _) =>
        {
            printed = [inspector, notes, .. head!.Lines().Select(l => l.Value)];
            var pdf = Path.Combine(_dir, $"Raport_control_LAB-PC_20261222_{++version}.pdf");
            File.WriteAllText(pdf, string.Join("\n", printed));
            return (Path.ChangeExtension(pdf, ".json"), pdf);
        };
        var signed = new List<string>();
        vm.SignReportFile = pdf =>
        {
            signed.Add(pdf);
            return (pdf.Replace(".pdf", "_semnat_ofiter.pdf"), new OfficialVerification(OfficialVerdict.Oficial, "ok", [], "AB", "Ofițer", "a", "b", null));
        };
        Finish(vm);
        vm.ManualItems[0].Answer = ManualAnswer.Yes;
        vm.Notes = "prima";

        vm.SignAsOfficerCommand.Execute(null);   // saves and signs
        var v1 = Saved(vm)!;
        Assert.True(File.Exists(v1));
        Assert.Equal([v1], signed);
        Assert.Contains("Raport semnat de", vm.OfficerStatus);

        vm.Notes = "a doua";
        AssertOutdated(vm, "notes after signing");

        // the header saved meanwhile appears on the next report; an unreadable one stops the save, and says so
        File.WriteAllText(header, "{ nu e json");
        vm.SaveReportCommand.Execute(null);
        Assert.Null(Saved(vm));
        Assert.Contains("antetul unității", vm.Status);
        ReportHeaderProfile.Save(new ReportHeaderProfile { Unit = "U.M. 09999", InspectorFunction = "ofițer de control" }, header);
        vm.SaveReportCommand.Execute(null);
        var v2 = Saved(vm)!;
        Assert.NotEqual(v1, v2);
        Assert.Contains(printed, t => t.Contains("U.M. 09999", StringComparison.Ordinal));
        Assert.Equal("ofițer de control", vm.InspectorFunction);
        Assert.DoesNotContain("Raport semnat de", vm.OfficerStatus);
        Assert.Equal("", vm.OfficerInfo);
        Assert.DoesNotContain("ATENȚIE", vm.SavedReportInfo);

        vm.SignAsOfficerCommand.Execute(null);
        Assert.Equal([v1, v2], signed);

        // a change of a measure, then a save without a signature: the page does not show v2's signature beside v3
        vm.CorrectiveActionItems[0].Measure = "alta";
        AssertOutdated(vm, "measure");
        vm.SignAsOfficerCommand.Execute(null);
        Assert.Equal(3, signed.Count);
        Assert.NotEqual(v2, signed[2]);

        vm.RegistrationNumber = "15/2026";
        vm.MarkingLevel = "SECRET DE SERVICIU";
        vm.AskAboutTyped = () => StationControlViewModel.TypedAnswer.Clear;   // typed after the last save: the page asks (ControlTypedAnswersTests)
        vm.FlowRestartCommand.Execute(null);   // „Control nou”
        Assert.Null(Saved(vm));
        Assert.Equal(("", "", ""), (vm.RegistrationNumber, vm.MarkingLevel, vm.Notes));
        Assert.False(vm.HasSavedReport);
        Assert.Equal("", vm.OfficerInfo);
        vm.SignAsOfficerCommand.Execute(null);
        Assert.Contains("Rulați întâi controlul", vm.Status);
        Assert.Equal(3, signed.Count);
    }

    [Fact]
    public void A_damaged_officer_list_stops_the_reconciliation_and_the_register_and_is_said()
    {
        var path = Path.Combine(_dir, "officers.json");
        File.WriteAllText(path, "{ nu e json");
        var cross = new CrossStationViewModel { OfficerList = new OfficerStore(path) };
        ((System.Collections.IList)typeof(CrossStationViewModel).GetField("_files", Private)!.GetValue(cross)!).Add("export.json");
        cross.FromDate = DateTime.Today.AddDays(-1);
        cross.ToDate = DateTime.Today;
        cross.ReconcileCommand.Execute(null);
        Assert.StartsWith("Confruntarea nu s-a făcut.", cross.Status);

        var register = new SignedMediaRegisterViewModel(new LogAnalyzer.Dfir.Registers.SignedMediaRegisterStore(Path.Combine(_dir, "media")), () => []) { OfficerList = new OfficerStore(path) };
        register.ImportSignedCommand.Execute(null);
        Assert.StartsWith("Registrul NU a fost importat.", register.Status);
    }
}
