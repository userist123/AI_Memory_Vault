using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Profile;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Operator operations that must appear in the sealed auth audit chain (control run, unmasked export, case removal, profile edits).</summary>
public sealed class OperationAuditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "opaudit_" + Guid.NewGuid().ToString("N"));
    public OperationAuditTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private AuthService Svc() => new(Path.Combine(_dir, "auth"));
    private static List<AuthAuditEntry> Entries(AuthService s) => Json.ReadLines<AuthAuditEntry>(s.AuditPath).ToList();

    [Fact]
    public void Control_started_and_finished_are_appended_with_their_facts()
    {
        var s = Svc();
        s.AuditOperation(null, OperationAudit.ControlStarted, OperationAudit.ControlStartedDetail("Standalone", "Standalone", true, 30, 2));
        s.AuditOperation(null, OperationAudit.ControlFinished, OperationAudit.ControlFinishedDetail("WS01", true, 40, 3, 2, 1));
        var e = Entries(s);
        var st = Assert.Single(e, x => x.Event == "control.started");
        Assert.Contains("edition=Standalone", st.Detail); Assert.Contains("elevated=da", st.Detail); Assert.Contains("30 zile", st.Detail);
        var fin = Assert.Single(e, x => x.Event == "control.finished");
        Assert.Contains("neconform=3", fin.Detail);
        Assert.Equal(LogAnalyzer.Dfir.Case.ChainStatus.Valid, s.VerifyAudit().Status);
    }

    [Fact]
    public void Unmasked_export_records_case_format_count_and_sha256_of_the_output()
    {
        var s = Svc();
        var file = Path.Combine(_dir, "out.csv");
        File.WriteAllText(file, "a,b\n1,2\n");
        s.AuditOperation(null, OperationAudit.ExportUnmasked, OperationAudit.ExportUnmaskedDetail("CASE-1", "csv", 1, file));
        var x = Assert.Single(Entries(s), e => e.Event == "export.unmasked");
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Contains("case=CASE-1", x.Detail); Assert.Contains("format=csv", x.Detail); Assert.Contains("items=1", x.Detail); Assert.Contains("sha256=" + sha, x.Detail);
    }

    [Fact]
    public void Removing_a_case_from_the_recent_list_is_appended_under_a_name_that_does_not_claim_a_deletion()
    {
        var s = Svc();
        s.AuditOperation(null, OperationAudit.CaseRemovedFromRecent, OperationAudit.CaseRemovedFromRecentDetail("CASE-9", "removed_from_recent_list"));
        Assert.Contains("case=CASE-9", Assert.Single(Entries(s), e => e.Event == "case.removed_from_recent").Detail);
        Assert.DoesNotContain(Entries(s), e => e.Event == "case.deleted");
    }

    [Fact]
    public void Audit_first_export_details_carry_the_phase_and_the_written_file_hash()
    {
        var file = Path.Combine(_dir, "out.pdf");
        File.WriteAllText(file, "pdf");
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Equal("case=C1; format=pdf; items=3; phase=intent", OperationAudit.ExportIntentDetail("C1", "pdf", 3));
        // planner #11 item 3: the destination (full path, drive, volume serial, medium) sits between the hash and the phase; with no resolver the medium is "necunoscut"
        Assert.Equal($"case=C1; format=pdf; items=3; sha256={sha}; path={Path.GetFullPath(file)}; drive=necunoscut; volume=; medium=necunoscut; phase=written", OperationAudit.ExportWrittenDetail("C1", "pdf", 3, file));
        Assert.Contains("phase=failed; error=IOException", OperationAudit.ExportFailedDetail("", "pdf", 3, "IOException"));
        Assert.StartsWith("case=(fără caz)", OperationAudit.ExportIntentDetail("", "csv", 0));
    }

    [Fact]
    public void Profile_edit_appends_before_after_hash_and_folder_change_only_when_the_table_changed()
    {
        var s = Svc();
        var before = new ProcedureProfile { ClassifiedFolders = [new ClassifiedFolderRow { Path = "D:/A", Note = "" }] };
        var sameFolders = new ProcedureProfile { ClassifiedFolders = [new ClassifiedFolderRow { Path = "D:/A", Note = "n" }] };
        var written = OperationAudit.AuditProfileSave(s, null, before, sameFolders, "p.json");
        Assert.Equal(["profile.edited"], written);

        var moved = new ProcedureProfile { ClassifiedFolders = [new ClassifiedFolderRow { Path = "D:/B", Note = "" }] };
        written = OperationAudit.AuditProfileSave(s, null, before, moved, "p.json");
        Assert.Equal(["profile.edited", "profile.classified_folders_changed"], written);

        Assert.Empty(OperationAudit.AuditProfileSave(s, null, before, before, "p.json"));   // nothing changed, nothing written
        var all = Entries(s);
        var ed = all.First(e => e.Event == "profile.edited");
        Assert.Contains("before_sha256=", ed.Detail); Assert.Contains("after_sha256=", ed.Detail);
        Assert.Contains("old_sha256=", all.Single(e => e.Event == "profile.classified_folders_changed").Detail);
        Assert.Equal(LogAnalyzer.Dfir.Case.ChainStatus.Valid, s.VerifyAudit().Status);
    }

    // ---- a name chosen by a person does not decide the result of the record (review R14C-1) ----

    private const string Forged = "Raport; phase=failed; error=IOException";

    [Fact]
    public void A_folder_or_a_signer_with_the_words_of_a_failure_is_recorded_as_the_success_it_was()
    {
        var s = Svc();
        var folder = Path.Combine(_dir, Forged);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "raport; phase=failed; sha256=00.csv");
        File.WriteAllText(file, "a,b");
        s.AuditOperation(null, OperationAudit.ExportUnmasked, OperationAudit.ExportBundleIntentDetail("C-1; phase=failed;", "csv", folder, [Path.GetFileName(file)]));
        s.AuditOperation(null, OperationAudit.ExportUnmasked, OperationAudit.ExportBundleFileDetail("C-1; phase=failed;", "csv", folder, file));
        s.AuditOperation(null, OperationAudit.ExportUnmasked, OperationAudit.ExportWrittenDetail("C-1; phase=failed;", "csv", 1, file));
        s.AuditOperation(null, OperationAudit.AnchorExported, OperationAudit.AnchorExportedDetail(3, "ABCD", "00", folder));
        s.AuditOperation(null, OperationAudit.ReportOfficerSigned, OperationAudit.OfficerSignedDetail(Forged, "aa", "bb", "cc", "Popescu; phase=failed; verdict=REFUZAT", "VALID"));
        s.AuditOperation(null, "report.signing_settings", "cheie de semnare=da; semnatar=„Popescu; phase=failed; Ion”");                       // written raw by a caller, as before

        var all = Entries(s).Where(e => e.Event != "audit.start").ToList();
        Assert.All(all, e => Assert.Equal("ok", e.Result));
        Assert.Equal(["intent", "written", "written"], all.Where(e => e.Event == OperationAudit.ExportUnmasked).Select(e => OperationAudit.PhaseOf(e.Detail)));
        var written = OperationAudit.Fields(all.First(e => OperationAudit.PhaseOf(e.Detail) == "written").Detail);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))), written["sha256"]);
        Assert.Equal("C-1, phase-failed,", written["case"]);
        Assert.Equal("VALID", OperationAudit.Fields(all.Single(e => e.Event == OperationAudit.ReportOfficerSigned).Detail)["verdict"]);
        Assert.Equal(LogAnalyzer.Dfir.Case.ChainStatus.Valid, s.VerifyAudit().Status);
    }

    [Fact]
    public void A_real_failure_stays_failed_whatever_the_case_is_named()
    {
        var s = Svc();
        s.AuditOperation(null, OperationAudit.ExportUnmasked, OperationAudit.ExportFailedDetail("C-1; phase=written", "pdf", 1, "IOException; phase=written"));
        s.AuditOperation(null, OperationAudit.WorkspaceEmptyFailed, "eșuată: IOException");
        s.AuditOperation(null, OperationAudit.ControlFailed, "motiv");
        s.AuditOperation(null, OperationAudit.WorkspaceEmpty, "golită");
        s.AuditOperation(null, OperationAudit.MediaRegisterRefused, "motiv; phase=failed; x");
        Assert.Equal([("export.unmasked", "failed"), ("workspace.empty_failed", "failed"), ("control.failed", "failed"), ("workspace.empty", "ok"), ("media_register.refused", "refused")],
            Entries(s).Where(e => e.Event != "audit.start").Select(e => (e.Event, e.Result)));
    }

    [Theory]
    [InlineData("obișnuit", "obișnuit")]
    [InlineData("a; b=c", "a, b-c")]
    [InlineData(" a;phase=failed;\r\nb ", "a,phase-failed, b")]
    public void A_text_of_a_person_becomes_a_value_that_adds_no_field(string text, string value)
    {
        Assert.Equal(value, OperationAudit.Value(text));
        Assert.Equal(["report", "sha256"], OperationAudit.Fields(OperationAudit.ReportGeneratedDetail(text + "; sha256=ff", "ab")).Keys.Order());
        Assert.Equal("ab", OperationAudit.Fields(OperationAudit.ReportGeneratedDetail(text + "; sha256=ff", "ab"))["sha256"]);
    }
}
