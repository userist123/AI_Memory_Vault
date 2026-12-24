using System;
using System.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Windows.Containment;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 12 N2: the detail of a contained program hides the password of its command line; the guard of a file names the buttons of the page that shows its sentence.</summary>
public sealed class SecretsOnContainmentPageTests
{
    [Fact]
    public void The_detail_of_a_contained_program_hides_the_password()
    {
        const string command = @"C:\Windows\System32\net.exe use \\10.0.0.5\c$ Wq7TopSecret /user:LAB\user";
        var scan = new ProcessScanReport { Process = new(5, "net.exe", @"C:\Windows\System32\net.exe", command, 4, "cmd.exe", @"C:\Windows\System32\cmd.exe", null, "user") };
        scan.SuspicionReasons.Add("rulat cu " + command);
        scan.Persistence.Add(new("Run", @"HKCU\...\Run", command));
        var incident = new ProcessIncident { IncidentId = "INC-1", CaseId = "C-1", ProgramPath = @"C:\Windows\System32\net.exe", Trigger = "alertă: " + command, Scan = scan, Actions = [new(DateTimeOffset.UtcNow, "process.suspend", command, true, "oprit " + command, "user")] };
        incident.Findings.Add(new Finding { FindingId = "F-1", RuleId = "R", Title = "t " + command, Description = "d " + command });
        var text = IncidentDetailFormatter.Format(incident);
        Assert.DoesNotContain("Wq7TopSecret", text);
        Assert.Contains(SecretMask.Hidden + @" /user:LAB\user", text);
        Assert.Equal(2, text.Split(SecretMask.Notice).Length);      // said once
        Assert.Equal(command, scan.Process.CommandLine);
    }

    [Fact]
    public void The_refusal_names_the_buttons_of_the_page_that_shows_it()
    {
        var path = Path.Combine(Path.GetTempPath(), "la_guard_" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{}");
        try
        {
            const string again = "apăsați „Reîncarcă antetul”", save = "Salvează antetul";
            var guard = new SaveGuard();
            Assert.EndsWith("apoi apăsați „Reîncarcă antetul”.", guard.Refusal(path, "folosit de alt program", out _, again, save));
            Assert.Contains("apăsați din nou „Salvează antetul”:", guard.Refusal(path, ReadFailure.Damaged, out _, again, save));
            guard.Loaded(path, false);
            Assert.Contains("Apăsați „Reîncarcă antetul”, apoi", guard.Refusal(path, null, out _, again, save));
            // a page that names none has the usual two
            Assert.EndsWith("apoi apăsați „Reîncarcă”.", new SaveGuard().Refusal(path, "folosit de alt program", out _));
            Assert.Contains("apăsați din nou „Salvează”:", new SaveGuard().Refusal(path, ReadFailure.Damaged, out _));
        }
        finally { File.Delete(path); }
    }
}
