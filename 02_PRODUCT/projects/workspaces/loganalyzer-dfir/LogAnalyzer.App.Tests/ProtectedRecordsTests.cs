using System.IO;
using System.Reflection;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Auth;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Review R18C, finding 5: the work log and the provenance ledger name evidence files, cases and alerts, and they were written beside the program, in Program Files, where every account can read
/// them. They are in the protected data folder now, and what an older version left beside the program is moved there once.
/// </summary>
public sealed class ProtectedRecordsTests : IDisposable
{
    private const string LedgerName = "provenance_ledger.json", OldLogName = "SOC_Audit_20261220.log", OldLine = "[2026-12-20 08:00:00 UTC] [alert.viewed] Acces la registry pe LAB-PC\r\n";
    private static readonly DateTime Then = new(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-records-" + Guid.NewGuid().ToString("N"));

    private string Program => Path.Combine(_root, "program");
    private string OldLogs => Path.Combine(Program, "AuditLogs");
    private string OldLog => Path.Combine(OldLogs, OldLogName);
    private string OldLedger => Path.Combine(Program, LedgerName);
    private string Data => Path.Combine(_root, "date", "AuditLogs", "LogAnalyzer.Test");
    private string Ledger => Path.Combine(Data, LedgerName);
    private string[] InData => [.. Directory.GetFiles(Data).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];
    private string Today => File.ReadAllText(Assert.Single(Directory.GetFiles(Data, "SOC_Audit_*.log"), f => Path.GetFileName(f) != OldLogName));

    public ProtectedRecordsTests() => Directory.CreateDirectory(Program);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void AnOlderVersionWroteALog()
    {
        Directory.CreateDirectory(OldLogs);
        File.WriteAllText(OldLog, OldLine);
        File.SetLastWriteTimeUtc(OldLog, Then);
    }

    private static string Source(string file)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder.FullName, "LogAnalyzer.Core"))) folder = folder.Parent!;
        return File.ReadAllText(Path.Combine(folder.FullName, "LogAnalyzer.Core", "Services", file));
    }

    /// <summary>The ledger of an older version: two entries, beside the program.</summary>
    private ProvenanceLedgerService AnOlderVersionWroteALedger()
    {
        var ledger = new ProvenanceLedgerService(OldLedger);
        ledger.AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "Scor 40/100");
        ledger.AppendEntry("MEDIA_SANITIZED_CERT_PDF", "certificat.pdf", "ab", "caz 12");
        File.SetLastWriteTimeUtc(OldLedger, Then);
        return ledger;
    }

    [Fact]
    public void The_application_writes_both_in_its_protected_data_folder_and_nothing_beside_the_program()
    {
        // the application makes them without a path (read, not run: they would write in the data folder of this computer): it is the folder of the accounts, kept for SYSTEM and the administrators
        var place = (string)typeof(AuditLogService).Assembly.GetType("LogAnalyzer.Core.Services.ProtectedRecords")!.GetProperty("Folder", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.StartsWith(Path.GetDirectoryName(AuthService.DefaultDir)! + Path.DirectorySeparatorChar, place);
        Assert.Contains("public AuditLogService() : this(ProtectedRecords.Folder, AppDomain.CurrentDomain.BaseDirectory) { }", Source("AuditLogService.cs"));
        Assert.Contains("public ProvenanceLedgerService() : this(Path.Combine(ProtectedRecords.Folder, ProtectedRecords.LedgerFileName), AppDomain.CurrentDomain.BaseDirectory) { }", Source("ProvenanceLedgerService.cs"));

        new AuditLogService(Data, Program).LogAction("import.failed", "Security.evtx");
        new ProvenanceLedgerService(Ledger, Program).AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "Scor 40/100");
        Assert.Contains("[import.failed] Security.evtx", Today);
        Assert.DoesNotContain("records.", Today);                                                       // nothing to take over: nothing is said
        Assert.Contains("Scor 40/100", File.ReadAllText(Ledger));
        Assert.Empty(Directory.GetFileSystemEntries(Program));
    }

    [Fact]
    public void What_an_older_version_wrote_is_moved_once_whole_and_with_its_date()
    {
        AnOlderVersionWroteALog();
        AnOlderVersionWroteALedger();
        var ledger = File.ReadAllBytes(OldLedger);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(OldLog, (UnixFileMode)0b111_111_111);

        new AuditLogService(Data, Program).LogAction("station.role", "CONTROL");
        Assert.Empty(Directory.GetFileSystemEntries(Program));
        Assert.Equal(OldLine, File.ReadAllText(Path.Combine(Data, OldLogName)));
        Assert.Equal(ledger, File.ReadAllBytes(Ledger));
        Assert.Equal(Then, File.GetLastWriteTimeUtc(Path.Combine(Data, OldLogName)));                    // not read as a record of today
        Assert.Equal(Then, File.GetLastWriteTimeUtc(Ledger));
        // a new file, not the old one under another name: that one would keep the rights it had in Program Files
        if (!OperatingSystem.IsWindows()) Assert.NotEqual((UnixFileMode)0b111_111_111, File.GetUnixFileMode(Path.Combine(Data, OldLogName)));
        Assert.Contains("[records.moved] Jurnalul de lucru și registrul versiunii de dinainte: 2 fișiere mutate din", Today);
        Assert.Contains("[station.role] CONTROL", Today);

        new AuditLogService(Data, Program).LogAction("station.role", "CONTROL");
        Assert.Single(Today.Split('\n'), l => l.Contains("records.", StringComparison.Ordinal));
        Assert.Equal(3, InData.Length);
    }

    [Fact]
    public void Only_the_files_of_the_application_are_taken_and_a_link_is_not_followed()
    {
        AnOlderVersionWroteALog();
        File.WriteAllText(Path.Combine(OldLogs, "nota.txt"), "a operatorului");
        File.WriteAllText(Path.Combine(Program, "license.lic"), "licență");
        new AuditLogService(Data, Program);
        Assert.Equal(["nota.txt"], Directory.GetFiles(OldLogs).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(Program, "license.lic")));
        Assert.Equal(2, InData.Length);

        var elsewhere = Path.Combine(_root, "altundeva");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "SOC_Audit_20261219.log"), "al altcuiva");
        Directory.Delete(OldLogs, true);
        try { Directory.CreateSymbolicLink(OldLogs, elsewhere); }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException) { return; }      // Windows without the right to make links
        new AuditLogService(Data, Program);
        Assert.True(File.Exists(Path.Combine(elsewhere, "SOC_Audit_20261219.log")));
        Assert.Equal(2, InData.Length);
        Directory.Delete(OldLogs);                                                                     // the link, not what it leads to
    }

    [Fact]
    public void The_chain_of_the_ledger_continues_and_its_verification_says_the_same()
    {
        var old = AnOlderVersionWroteALedger();
        var said = old.ValidateLedgerIntegrity();
        Assert.True(said.IsValid);

        var moved = new ProvenanceLedgerService(Ledger, Program);
        Assert.Equal(said, moved.ValidateLedgerIntegrity());
        Assert.Equal(old.GetEntries().Select(e => e.EntryHash), moved.GetEntries().Select(e => e.EntryHash));
        Assert.False(File.Exists(OldLedger));

        var next = moved.AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "Scor 10/100");
        Assert.Equal((3, old.GetEntries()[^1].EntryHash), (next.SequenceNumber, next.PreviousEntryHash));
        var after = new ProvenanceLedgerService(Ledger, Program);
        Assert.Equal(3, after.GetEntries().Count);
        Assert.True(after.ValidateLedgerIntegrity().IsValid);
    }

    [Theory]
    [InlineData("Scor 40/100", "Scor 90/100")]                                                          // an entry changed by hand
    [InlineData("[", "{ not json")]                                                                     // a file that cannot be read
    public void A_ledger_that_was_already_damaged_is_moved_as_it_is_and_reported_the_same(string from, string to)
    {
        AnOlderVersionWroteALedger();
        File.WriteAllText(OldLedger, File.ReadAllText(OldLedger).Replace(from, to));
        var damaged = File.ReadAllBytes(OldLedger);
        var said = new ProvenanceLedgerService(OldLedger).ValidateLedgerIntegrity();
        Assert.False(said.IsValid);

        var moved = new ProvenanceLedgerService(Ledger, Program);
        var now = moved.ValidateLedgerIntegrity();
        Assert.Equal((false, said.FailedAtSequence), (now.IsValid, now.FailedAtSequence));
        Assert.Equal(said.Message.Split(Program)[0], now.Message.Split(Data)[0]);                       // the same words; only the place is another
        Assert.Equal(damaged, File.ReadAllBytes(Ledger));
        Assert.False(File.Exists(OldLedger));
    }

    [Fact]
    public void A_move_stopped_before_the_old_file_was_deleted_is_finished_at_the_next_start_without_a_second_copy()
    {
        AnOlderVersionWroteALog();
        AnOlderVersionWroteALedger();
        var (log, ledger) = (File.ReadAllBytes(OldLog), File.ReadAllBytes(OldLedger));
        new AuditLogService(Data, Program);
        new ProvenanceLedgerService(Ledger, Program).AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "Scor 10/100");
        File.AppendAllText(Path.Combine(Data, OldLogName), "o linie de după mutare\n");
        Directory.CreateDirectory(OldLogs);
        File.WriteAllBytes(OldLog, log);                                                               // as if the old ones had not been deleted
        File.WriteAllBytes(OldLedger, ledger);

        new AuditLogService(Data, Program);
        var after = new ProvenanceLedgerService(Ledger, Program);
        Assert.Empty(Directory.GetFileSystemEntries(Program));
        Assert.Equal(3, InData.Length);
        Assert.Equal(OldLine + "o linie de după mutare\n", File.ReadAllText(Path.Combine(Data, OldLogName)));
        Assert.Equal(3, after.GetEntries().Count);
        Assert.True(after.ValidateLedgerIntegrity().IsValid);
    }

    [Fact]
    public void Another_history_under_the_same_name_is_kept_beside_it_and_none_is_changed()
    {
        new ProvenanceLedgerService(Ledger, Program).AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "a stației");
        File.WriteAllText(Path.Combine(Data, OldLogName), "al stației\n");
        var mine = File.ReadAllBytes(Ledger);
        AnOlderVersionWroteALog();
        AnOlderVersionWroteALedger();
        var (log, ledger) = (File.ReadAllBytes(OldLog), File.ReadAllBytes(OldLedger));

        new AuditLogService(Data, Program);
        Assert.Empty(Directory.GetFileSystemEntries(Program));
        Assert.Equal("al stației\n", File.ReadAllText(Path.Combine(Data, OldLogName)));
        Assert.Equal(log, File.ReadAllBytes(Path.Combine(Data, "SOC_Audit_20261220.anterior-1.log")));
        Assert.Equal(mine, File.ReadAllBytes(Ledger));
        Assert.Equal(ledger, File.ReadAllBytes(Path.Combine(Data, "provenance_ledger.anterior-1.json")));
        Assert.True(new ProvenanceLedgerService(Path.Combine(Data, "provenance_ledger.anterior-1.json")).ValidateLedgerIntegrity().IsValid);
    }

    [Fact]
    public void A_file_that_cannot_be_moved_now_stays_whole_is_said_and_no_new_chain_takes_its_place()
    {
        AnOlderVersionWroteALog();
        AnOlderVersionWroteALedger();
        using (new FileStream(OldLog, FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(OldLedger, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            new AuditLogService(Data, Program);
            Assert.Contains("[records.not_moved] Rămase lângă program", Today);
            Assert.Contains(OldLogName, Today);
            Assert.Contains(LedgerName, Today);
            var ledger = new ProvenanceLedgerService(Ledger, Program);
            Assert.Contains("nu a putut fi mutat", ledger.LoadError);
            ledger.AppendEntry("RISK_EVALUATION_COMPLETED", "SQLite Event Store", "-", "între timp");
            Assert.False(ledger.ValidateLedgerIntegrity().IsValid);
            Assert.False(File.Exists(Ledger));
            Assert.Single(Directory.GetFiles(Data, "provenance_ledger.after-load-failure-*.json"));      // in the protected folder, never beside the program
        }
        Assert.Equal(OldLine, File.ReadAllText(OldLog));

        new AuditLogService(Data, Program);
        var after = new ProvenanceLedgerService(Ledger, Program);
        Assert.Equal(2, after.GetEntries().Count);
        Assert.True(after.ValidateLedgerIntegrity().IsValid);
        Assert.Empty(Directory.GetFileSystemEntries(Program));
    }
}
