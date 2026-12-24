using Xunit;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A control run while the profile or a register could not be read says so and gives no verdict that depends on it.</summary>
public sealed class UnreadControlInputsTests
{
    private const string Held = "fișierul este ținut deschis de alt program";

    private static ControlReport Report(params UnreadInput[] unread)
    {
        var f = new StationFacts { CollectedUtc = DateTimeOffset.UtcNow, FolderAudits = [] };   // the profile reached the control and names no folder
        UnreadControlInputs.Record(f, unread);
        return new ControlReport { Facts = f };
    }

    private static ControlCheck Check(string id, ControlStatus status, string detail = "Profilul de proceduri nu definește.") => new(id, "Audit", id, status, detail, [], "");

    [Fact]
    public void An_unread_profile_makes_the_dependent_checks_undetermined_and_is_said_on_page_1_and_in_3b()
    {
        var r = Report(new UnreadInput(UnreadControlInputs.Profile, Held));
        foreach (var id in new[] { "A10", "A15", "A18", "S07", "S09" }) r.Checks.Add(Check(id, ControlStatus.Conform));
        r.Checks.Add(Check("P14", ControlStatus.Conform, "Accesul la stocare amovibilă este blocat."));
        r.Checks.Add(Check("P01", ControlStatus.Neconform, "alt lucru"));
        UnreadControlInputs.Apply(r);

        foreach (var c in r.Checks.Where(c => c.Id is not ("P14" or "P01")))
        {
            Assert.Equal(ControlStatus.Nedeterminat, c.Status);
            Assert.Equal(UndeterminedCause.SursaNecitita, c.Cause);
            Assert.Contains("Profilul de proceduri nu a putut fi citit (" + Held + ")", c.Detail);
            Assert.DoesNotContain("nu definește", c.Detail);
        }
        Assert.Equal(ControlStatus.Conform, r.Checks.Single(c => c.Id == "P14").Status);
        Assert.Equal(ControlStatus.Neconform, r.Checks.Single(c => c.Id == "P01").Status);
        Assert.Contains(ControlConclusion.Build(r).NotChecked, l => l.StartsWith("Profilul de proceduri nu a putut fi citit"));
        var lines = string.Join("\n", ControlReportPdf.ClassifiedSectionLines(r).Select(l => l.Text));
        Assert.Contains("Profilul de proceduri nu a putut fi citit (" + Held + ")", lines);
        Assert.DoesNotContain("nu definește foldere clasificate", lines);
    }

    [Fact]
    public void A_read_profile_leaves_the_checks_alone()
    {
        var r = Report();
        r.Checks.Add(Check("A10", ControlStatus.Conform));
        UnreadControlInputs.Apply(r);
        Assert.Equal(ControlStatus.Conform, r.Checks[0].Status);
        Assert.Contains("nu definește foldere clasificate", ControlReportPdf.ClassifiedSectionLines(r)[0].Text);
    }

    [Fact]
    public void An_unread_transfer_register_never_calls_an_exit_unjustified()
    {
        var r = Report(new UnreadInput(UnreadControlInputs.Transfers, Held));
        var file = new ClassifiedFileReport { Path = @"C:\Clasificat\a.docx" };
        file.Exits.Add(new ClassifiedExit(default, ExitVerdict.Unjustified, null, "user", "a.docx", "E:", "copiat", [], "", []));
        r.Classified = new ClassifiedAccessReport();
        r.Classified.Files.Add(file);
        r.Checks.Add(Check("A15", ControlStatus.Neconform));
        UnreadControlInputs.Apply(r);
        Assert.Equal(0, file.Unjustified);
        Assert.Equal(1, file.ToVerify);
        Assert.Equal(ControlStatus.Nedeterminat, r.Checks[0].Status);
        Assert.Contains("Registrul transferurilor nu a putut fi citit", r.Checks[0].Detail);
    }

    private static ControlReport ExitsAndAuditChange()
    {
        var r = Report(new UnreadInput(UnreadControlInputs.Transfers, Held));
        var file = new ClassifiedFileReport { Path = @"C:\Clasificat\a.docx" };
        var at = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);
        file.Exits.Add(new ClassifiedExit(default, ExitVerdict.Unjustified, at, "user", "a.docx", "E:", "copiat", [], "", []));
        r.Classified = new ClassifiedAccessReport();
        r.Classified.Files.Add(file);
        r.Facts.Coverage.Add(new ChannelCoverage("Security", at.AddDays(-30), 100, true, ""));
        r.Classified.SecurityChanges.Add(new ClassifiedSecurityChange(at, "user", "p.exe", @"C:\Clasificat", true, "Security 4907 RecordID 7"));
        r.Actions.Add(new ActionEntry(at, "user", "informație clasificată: suport (NEJUSTIFICATĂ)", "a.docx → E:", ""));
        r.Checks.Add(Check("A15", ControlStatus.Neconform, "1 ieșire NEJUSTIFICATĂ."));
        return r;
    }

    [Fact]
    public void Changed_audit_rules_keep_A15_NECONFORM_although_the_transfer_register_is_unread()
    {
        var r = ExitsAndAuditChange();
        UnreadControlInputs.Apply(r);
        var c = r.Checks[0];
        Assert.Equal(ControlStatus.Neconform, c.Status);
        Assert.Contains("regulile de audit", c.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Registrul transferurilor nu a putut fi citit (" + Held + ")", c.Detail);
        Assert.Contains("nu se știe dacă există aprobare", c.Detail);
        Assert.DoesNotContain("NEJUSTIFICAT", c.Detail);
        Assert.DoesNotContain("urmă de verificat", c.Detail);
        Assert.Contains(c.Evidence, e => e.Contains("Security 4907 RecordID 7"));
        Assert.DoesNotContain(c.Evidence, e => e.Contains("NEJUSTIFICAT"));
        Assert.DoesNotContain("NEJUSTIFICAT", r.Actions[0].Action);
    }

    // control × proved NECONFORM by something that WAS read × the register that could not be read: the verdict stays
    [Theory]
    [InlineData(UnreadControlInputs.Updates, "A15")]
    [InlineData(UnreadControlInputs.Updates, "P28")]
    [InlineData(UnreadControlInputs.Updates, "S08")]
    [InlineData(UnreadControlInputs.Updates, "S09")]
    [InlineData(UnreadControlInputs.Transfers, "S04")]
    [InlineData(UnreadControlInputs.Transfers, "S06")]
    [InlineData(UnreadControlInputs.Users, "U07")]
    [InlineData(UnreadControlInputs.Users, "C01")]
    [InlineData(UnreadControlInputs.Interventions, "S01")]
    [InlineData(UnreadControlInputs.Backups, "S09")]
    [InlineData(UnreadControlInputs.Profile, "U07")]
    [InlineData(UnreadControlInputs.Profile, "A05")]
    [InlineData(UnreadControlInputs.Officers, "A13")]
    public void An_unread_register_does_not_take_away_a_NECONFORM_proved_elsewhere(string register, string id)
    {
        var r = Report(new UnreadInput(register, Held));
        r.Checks.Add(Check(id, ControlStatus.Neconform, "dovedit"));
        UnreadControlInputs.Apply(r);
        Assert.Equal(ControlStatus.Neconform, r.Checks[0].Status);
    }
}
