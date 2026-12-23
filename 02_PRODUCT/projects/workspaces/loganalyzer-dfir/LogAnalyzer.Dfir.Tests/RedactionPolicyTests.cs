using System.Security.Cryptography;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Master plan 6.15: the redaction policy (categories, reversible or not), the preview, the record, the reveal, and the case left untouched.</summary>
public sealed class RedactionPolicyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_red_" + Guid.NewGuid().ToString("N"));
    public RedactionPolicyTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static List<TimelineEvent> Timeline() =>
    [
        new()
        {
            Time = Timestamp.FromUtc(new DateTime(2026, 11, 7, 9, 0, 0, DateTimeKind.Utc), "x", "test"), Source = "EventLog:Security", EvidenceId = "EV-1", EventId = "4624",
            Host = "WS01", User = "ion.popescu", RemoteIp = "10.66.0.21", Summary = "Logon ion.popescu de pe 10.66.0.21 la WS01, SID S-1-5-21-1-2-3-1105", Locator = "EventRecordID=7",
        },
    ];

    private CaseWorkspace Case() => InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "red", TestScopes.Valid());

    [Fact]
    public void A_category_the_policy_does_not_mask_stays_readable_while_the_others_are_masked()
    {
        var policy = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Users, PiiCategory.Hosts, PiiCategory.Sids]);
        var m = policy.Apply(PiiMasker.FromTimeline(Timeline())).Mask(Timeline()[0]);
        Assert.Contains("10.66.0.21", m.Summary);                                   // addresses kept
        Assert.Equal("10.66.0.21", m.RemoteIp);
        Assert.DoesNotContain("ion.popescu", m.Summary);
        Assert.DoesNotContain("WS01", m.Summary);
        Assert.DoesNotContain("S-1-5-21-1-2-3-1105", m.Summary);
        Assert.StartsWith("Utilizator-", m.User);

        var all = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(Timeline())).Mask(Timeline()[0]);
        Assert.DoesNotContain("10.66.0.21", all.Summary);
    }

    /// <summary>
    /// Tester P3-24: in the masked report the address of the other end was „IP-1”, but the number by which AnyDesk knows it was printed, twice; and the identity of a volume was masked only by half
    /// („volumul 01dc000000000001-Serial-4”).
    /// </summary>
    [Fact]
    public void The_number_of_the_remote_partner_and_the_whole_identity_of_a_volume_are_masked()
    {
        static TimelineEvent Row(string source, string summary, params (string K, string V)[] f) => new()
        {
            Time = Timestamp.FromUtc(new DateTime(2026, 11, 11, 9, 5, 0, DateTimeKind.Utc), "x", "test"), Source = source, EvidenceId = "EV-7", Locator = "connection_trace.txt:line=1", Summary = summary,
            Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
        };
        List<TimelineEvent> rows =
        [
            Row("AnyDesk", "AnyDesk: sesiune de intrare, acceptată, partener 000000001, ora locală 2026-11-11 11:05", ("Remote Id", "000000001"), ("Remote Id Valid", "da")),
            Row("TeamViewer", "TeamViewer (jurnal): sesiune de intrare acceptată, partener 123456789", ("Remote Id", "123456789"), ("Other Remote Ids", "987654321, 555666777"), ("Partner Name", "Popescu Ion")),
            Row("Prefetch", "SITUATIE.EXE (volumul 01dc000000000001-de400c00)", ("VolumeSerial", "de400c00")),
        ];
        var masker = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(rows));
        var masked = rows.Select(r => masker.Mask(r)).ToList();
        Assert.Matches(@"acceptată, partener Serial-\d+, ora locală 2026-11-11 11:05$", masked[0].Summary);
        Assert.Equal("da", masked[0].Fields["Remote Id Valid"]);
        Assert.Matches(@"^Serial-\d+$", masked[0].Fields["Remote Id"]);
        var all = string.Join("\n", masked.SelectMany(m => m.Fields.Values.Append(m.Summary)));
        foreach (var secret in new[] { "000000001", "123456789", "987654321", "555666777", "Popescu", "01dc", "de400c00" }) Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"^SITUATIE\.EXE \(volumul Serial-\d+\)$", masked[2].Summary);
        Assert.Equal(masked[2].Summary, masker.Mask(masked[2].Summary));
        // the same number in a sentence of a finding, and the same volume as Prefetch writes it
        Assert.Equal($"o sesiune de la partenerul {masked[0].Fields["Remote Id"]}", masker.Mask("o sesiune de la partenerul 000000001"));
        Assert.Equal($@"\VOLUME{{{masked[2].Fields["VolumeSerial"]}}}\X.EXE", masker.Mask(@"\VOLUME{01dc000000000001-de400c00}\X.EXE"));

        // where the policy leaves the serials readable, the identity comes back whole
        var kept = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Users]).Apply(PiiMasker.FromTimeline(rows));
        Assert.Equal(rows[2].Summary, kept.Mask(rows[2]).Summary);
        Assert.Equal(@"\VOLUME{01dc000000000001-de400c00}\X.EXE", kept.Mask(@"\VOLUME{01dc000000000001-de400c00}\X.EXE"));
        Assert.Contains("numele folderelor și ale documentelor (de exemplu „Proiect-Demo”)", RedactionPolicy.NotSeen);
    }

    [Fact]
    public void An_irreversible_export_keeps_no_table_and_cannot_be_revealed()
    {
        var ws = Case();
        var masker = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(Timeline()));
        var outFile = Path.Combine(_dir, "out.csv");
        File.WriteAllText(outFile, masker.Mask(Timeline()[0].Summary));
        var rec = Redactions.Record(ws, RedactionPolicy.Default, masker, "cronologie CSV", outFile, "tester");
        Assert.Empty(rec.MappingFile);
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(ws.Root, "Reports", "Redactions")), f => f.EndsWith(".dpapi", StringComparison.Ordinal));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outFile))), rec.OutputSha256);
        Assert.Equal(Redactions.CaseState(ws), rec.CaseStateSha256);
        var (orig, msg) = Redactions.Reveal(ws, rec.Id, "Utilizator-1", "test", "tester");
        Assert.Null(orig);
        Assert.Contains("ireversibil", msg);
        Assert.Contains(File.ReadAllLines(ws.AuditChainPath), l => l.Contains("redaction.recorded") && l.Contains(rec.Id));
    }

    [Fact]
    public void A_reversible_export_reveals_one_value_with_a_reason_and_the_audit_never_holds_the_original()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ws = Case();
        var policy = new RedactionPolicy(RedactionMode.Reversible, RedactionPolicy.All);
        var masker = policy.Apply(PiiMasker.FromTimeline(Timeline()));
        var masked = masker.Mask(Timeline()[0]);
        var outFile = Path.Combine(_dir, "out.csv");
        File.WriteAllText(outFile, masked.Summary);
        var rec = Redactions.Record(ws, policy, masker, "cronologie CSV", outFile, "tester");
        Assert.NotEmpty(rec.MappingFile);
        Assert.DoesNotContain("ion.popescu", File.ReadAllText(Path.Combine(ws.Root, "Reports", "Redactions", rec.MappingFile)));   // encrypted, not plain

        Assert.Null(Redactions.Reveal(ws, rec.Id, masked.User, "  ", "tester").Original);       // a reason is required
        var (orig, _) = Redactions.Reveal(ws, rec.Id, masked.User, "cerere procuror nr. 12", "tester");
        Assert.Equal("ion.popescu", orig);
        var audit = File.ReadAllText(ws.AuditChainPath);
        Assert.Contains("redaction.revealed", audit);
        Assert.DoesNotContain("ion.popescu", audit);
    }

    [Fact]
    public void A_modified_table_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ws = Case();
        var policy = new RedactionPolicy(RedactionMode.Reversible, RedactionPolicy.All);
        var masker = policy.Apply(PiiMasker.FromTimeline(Timeline()));
        var u = masker.Mask(Timeline()[0]).User;
        var outFile = Path.Combine(_dir, "o.csv"); File.WriteAllText(outFile, "x");
        var rec = Redactions.Record(ws, policy, masker, "cronologie CSV", outFile, "tester");
        var map = Path.Combine(ws.Root, "Reports", "Redactions", rec.MappingFile);
        File.SetAttributes(map, FileAttributes.Normal);
        var b = File.ReadAllBytes(map); b[^1] ^= 1; File.WriteAllBytes(map, b);
        var (orig, msg) = Redactions.Reveal(ws, rec.Id, u, "motiv", "tester");
        Assert.Null(orig);
        Assert.Contains("modificată", msg);
    }

    [Fact]
    public void A_record_edited_to_point_at_another_table_or_path_is_not_followed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ws = Case();
        var policy = new RedactionPolicy(RedactionMode.Reversible, RedactionPolicy.All);
        var masker = policy.Apply(PiiMasker.FromTimeline(Timeline()));
        var u = masker.Mask(Timeline()[0]).User;
        var outFile = Path.Combine(_dir, "o.csv"); File.WriteAllText(outFile, "x");
        var a = Redactions.Record(ws, policy, masker, "k", outFile, "t");
        var b = Redactions.Record(ws, policy, masker, "k", outFile, "t");
        var json = Path.Combine(ws.Root, "Reports", "Redactions", a.Id + ".json");
        foreach (var target in new[] { b.MappingFile, "..\\..\\Evidence\\evidence_index.jsonl" })
        {
            File.SetAttributes(json, FileAttributes.Normal);
            File.WriteAllText(json, File.ReadAllText(json).Replace(File.ReadAllText(json).Contains(a.MappingFile) ? a.MappingFile : b.MappingFile, target.Replace("\\", "\\\\")));
            var (orig, msg) = Redactions.Reveal(ws, a.Id, u, "motiv", "t");
            Assert.Null(orig);
            Assert.Contains("altă tabelă", msg);
        }
    }

    [Fact]
    public void Redacting_never_changes_the_case_evidence_or_analysis_and_the_preview_does_not_touch_the_rows()
    {
        var ws = Case();
        var src = Path.Combine(_dir, "ev.txt"); File.WriteAllText(src, "ion.popescu 10.66.0.21");
        InvestigationPipeline.Import(ws, [src]);
        string Snapshot() => string.Join("\n", Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Reports" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "Logs" + Path.DirectorySeparatorChar))
            .Order(StringComparer.Ordinal).Select(f => f + "=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
        var before = Snapshot();
        var tl = Timeline();
        var masker = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(tl));
        var preview = Redactions.Preview(tl, [], masker);
        var row = Assert.Single(preview);
        Assert.Contains("ion.popescu", row.Before);
        Assert.DoesNotContain("ion.popescu", row.After);
        Assert.Equal("ion.popescu", tl[0].User);                                   // the case rows are not changed by masking
        var outFile = Path.Combine(_dir, "o.csv"); File.WriteAllText(outFile, row.After);
        Redactions.Record(ws, RedactionPolicy.Default, masker, "cronologie CSV", outFile, "tester");
        Assert.Equal(before, Snapshot());
        Assert.Single(Redactions.List(ws));
    }

    [Fact]
    public void Keeping_users_never_reveals_an_email_or_a_domain_that_stays_masked()
    {
        var e = Timeline()[0];
        var ev = new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = "EV-2", Host = "WS01", User = "ion@contoso.com", Summary = @"Deschis C:\Users\ion.CONTOSO\doc.txt de LAB\ion", Locator = "x" };
        ev.Fields["TargetUserName"] = "ion@contoso.com"; ev.Fields["TargetDomainName"] = "CONTOSO";
        var masker = PiiMasker.FromTimeline([ev]);
        masker.KnownHost("CONTOSO");
        var m = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Hosts, PiiCategory.Emails, PiiCategory.Addresses, PiiCategory.Sids, PiiCategory.Serials]).Apply(masker).Mask(ev);
        Assert.DoesNotContain("contoso.com", m.User);
        Assert.DoesNotContain("contoso.com", m.Fields["TargetUserName"]);
        Assert.DoesNotContain("CONTOSO", m.Summary);
    }

    [Fact]
    public void A_read_only_case_takes_no_record_a_missing_output_is_refused_and_reveal_takes_only_a_pseudonym()
    {
        var ws = Case();
        var masker = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(Timeline()));
        Assert.Throws<InvalidOperationException>(() => Redactions.Record(ws, RedactionPolicy.Default, masker, "k", Path.Combine(_dir, "nu-exista.csv"), "t"));
        var outFile = Path.Combine(_dir, "o.csv"); File.WriteAllText(outFile, "x");
        var rec = Redactions.Record(ws, RedactionPolicy.Default, masker, "k", outFile, "t");
        var (_, msg) = Redactions.Reveal(ws, rec.Id, "ion.popescu", "motiv", "t");
        Assert.Contains("pseudonim din export", msg);
        Assert.DoesNotContain("ion.popescu", File.ReadAllText(ws.AuditChainPath));
        ws.MarkReadOnly("sigilat");
        Assert.Throws<InvalidOperationException>(() => Redactions.Record(ws, RedactionPolicy.Default, masker, "k", outFile, "t"));
    }

    [Fact]
    public void A_upn_seen_as_account_and_as_email_never_breaks_the_mapping_or_the_record()
    {
        // lab 2026-11-08 (Arhipelag, DC01 Security log): the export crashed on Administrator@LAB.LOCAL learned twice
        var e = Timeline()[0];
        var ev = new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = "EV-3", Host = "DC01", User = "Administrator@LAB.LOCAL", Summary = "4769 Administrator@LAB.LOCAL", Locator = "y" };
        ev.Fields["TargetUserName"] = "Administrator@LAB.LOCAL";
        var masker = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Users, PiiCategory.Emails]).Apply(PiiMasker.FromTimeline([ev, .. Timeline()]));
        masker.KnownUser("Administrator@LAB.LOCAL");
        var m = masker.Mask(ev);
        Assert.DoesNotContain("Administrator@LAB.LOCAL", m.Summary + m.User + m.Fields["TargetUserName"]);
        Assert.NotEmpty(masker.Mapping);
        var ws = Case();
        var outFile = Path.Combine(_dir, "u.csv"); File.WriteAllText(outFile, m.Summary);
        Assert.NotNull(Redactions.Record(ws, RedactionPolicy.Default, masker, "k", outFile, "t"));
    }

    [Fact]
    public void Two_records_in_the_same_second_get_distinct_ids_and_a_bad_id_is_refused()
    {
        var ws = Case();
        var masker = RedactionPolicy.Default.Apply(PiiMasker.FromTimeline(Timeline()));
        var outFile = Path.Combine(_dir, "o.csv"); File.WriteAllText(outFile, "x");
        var a = Redactions.Record(ws, RedactionPolicy.Default, masker, "k", outFile, "t");
        var b = Redactions.Record(ws, RedactionPolicy.Default, masker, "k", outFile, "t");
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(2, Redactions.List(ws).Count);
        Assert.Contains("nu este valid", Redactions.Reveal(ws, "..\\x", "a", "m", "t").Message);
    }
}
