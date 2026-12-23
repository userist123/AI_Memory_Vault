using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R10b, findings 1-5: the masked report and the masked timeline of one case go to a reader outside the institution. An identifier of every kind is planted in every
/// place that is printed; none may be found in the text of the PDF, in its header and footer, in its metadata, in the CSV beside it or in the proposed file names, and the
/// same thing must have the same pseudonym in both files.
/// </summary>
[Collection("PlainStory.CurrentPersonOf")]
public sealed class MaskedOutputsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-masked-").FullName;
    private readonly Func<string, string?>? _register = PlainStory.CurrentPersonOf;

    public void Dispose()
    {
        PlainStory.CurrentPersonOf = _register;
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_root, true);
    }

    private const string CaseId = "CASE-PC01-20261222-101500";

    /// <summary>What must not be found anywhere; the first word of each line is only for the message.</summary>
    private static readonly (string Kind, string Secret)[] Planted =
    [
        ("stație", "PC01"), ("stație din perimetru", "SRV-ARH"), ("stație din fapte", "LAB-WS02"), ("server de fișiere", "FISIERE7"), ("server necunoscut", "NAS-SEDIU"), ("server web", "portalintern"),
        ("cont", "popescu"), ("cont cu domeniu", "ionescu.d"), ("cont local", "georgescu"), ("cont de profil", "tudorache"), ("domeniu", "MINISTERUL"), ("cont de calculator", "PC44"), ("operator", "operator.secret"),
        ("investigator", "Vasilescu"), ("aprobator", "Constantinescu"), ("persoană din registrul de medii", "Dragomir"), ("persoană din registrul de utilizatori", "Marinescu"), ("persoană din marcaj", "Stoica"),
        ("IPv4", "10.20.30.40"), ("IPv4", "192.168.77.5"), ("IPv4 public", "203.0.113.77"), ("IPv6", "2001:db8:85a3"), ("MAC", "aa:bb:cc:dd:ee:01"), ("MAC", "AA-BB-CC-DD-EE-02"),
        ("SID", "1111111111-2222222222"), ("e-mail", "ana.pop@"), ("DNS", "unitate-mil"), ("DNS", "minister.local"),
        ("serie", "SN77AB1234"), ("serie de volum", "1A2B-3C4D"), ("serie de volum", "1A2B3C4D"), ("serie numai din formă", "AA00000000000489"), ("GUID de volum", "0a1b2c3d4e5f"),
    ];

    private InvestigationResult Case()
    {
        var info = new CaseInfo
        {
            CaseId = CaseId, Name = "Verificare PC01, popescu", Host = "PC01", User = "popescu", Investigator = "Vasilescu Ana", Timezone = "UTC", CreatedAtUtc = new DateTimeOffset(2026, 12, 22, 10, 15, 0, TimeSpan.Zero),
            Notes = "Stația PC01 a fost ridicată de la popescu.",
            Scope = new CaseScope
            {
                Purpose = "Verificarea stației PC01, folosită de popescu.", PeriodFromUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
                SystemsInScope = ["PC01", "SRV-ARH"], Approver = "Constantinescu Radu", LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified,
                AuthorizingAct = "Ordin 12/2026 pentru PC01", Marking = "Nesecret, exemplarul 1, resp. Stoica Dan, PC01", Notes = "Contact: ana.pop@unitate-mil.example.",
            },
        };
        var ws = CaseWorkspace.Create(Path.Combine(_root, "case"), info);
        var src = Path.Combine(_root, "CV_popescu.docx");
        File.WriteAllText(src, "x");
        InvestigationPipeline.Import(ws, [src]);
        var item = ws.LoadEvidence()[0];
        var r = new InvestigationResult { Case = ws };
        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        TimelineEvent Row(int minutes, string host, string user, string summary, params (string Key, string Value)[] fields)
        {
            var e = new TimelineEvent { Time = Timestamp.FromUtc(at.AddMinutes(minutes), "x", "test"), Source = "EventLog:Security", EvidenceId = item.EvidenceId, EventId = "4624", Host = host, User = user, Summary = summary, Locator = $"EventRecordID={minutes}" };
            foreach (var (k, v) in fields) e.Fields[k] = v;
            return e;
        }
        r.Timeline.AddRange(
        [
            Row(1, "PC01", @"MINISTERUL\ionescu.d", @"Autentificare MINISTERUL\ionescu.d de la 10.20.30.40.", ("TargetUserName", "ionescu.d"), ("TargetDomainName", "MINISTERUL"), ("IpAddress", "10.20.30.40"), ("WorkstationName", "LAB-WS02")),
            Row(2, "PC01.minister.local", "popescu", "Conexiune de la 2001:db8:85a3::8a2e:370:7334, apoi de la 203.0.113.77; adaptor aa:bb:cc:dd:ee:01.", ("SubjectUserName", "PC44$"), ("SubjectUserSid", "S-1-5-21-1111111111-2222222222-3333333333-1001")),
            Row(3, "PC01", "georgescu", @"Fișierul C:\Users\tudorache\Desktop\CV_popescu.docx a fost copiat pe \\FISIERE7\acte.", ("Path", @"C:\Users\tudorache"), ("Mail", "Trimis către ana.pop@unitate-mil.example.")),
            Row(4, "PC01", "popescu", @"Suport conectat: USBSTOR\Disk&Ven_X&Prod_Y&Rev_1.00\SN77AB1234&0, volum 1A2B-3C4D (\VOLUME{01dc3f5a6b7c8d9e-1a2b3c4d}), Volume{d3000000-0000-11ee-8000-0a1b2c3d4e5f}.", ("SerialNumber", "SN77AB1234")),
        ]);
        PlainStory.CurrentPersonOf = new UsersRegister { Rows = [new UserRow { Person = "Marinescu Ștefan", Accounts = "georgescu" }] }.PersonOf;
        Finding Of(int n, string user, string title, string description, string plainWhat, string quote) => new()
        {
            FindingId = $"F-{1000 + n}", RuleId = "TEST-RULE", Title = title, Description = description, Severity = Severity.High, Classification = Classification.Direct, Confidence = Confidence.High, Host = "PC01", User = user,
            PlainWhat = plainWhat, ClassificationReason = "Adresa 192.168.77.5: necunoscută.", FirstSeenUtc = new DateTimeOffset(at).AddMinutes(n), LastSeenUtc = new DateTimeOffset(at).AddMinutes(n + 5),
            SupportingEvidence = [new EvidenceRef(item.EvidenceId, $"EventRecordID={n}", "Rândul din jurnal despre popescu.", item.Sha256, quote)],
        };
        var f1 = Of(1, @"MINISTERUL\ionescu.d", "Parole încercate de la 10.20.30.40.", "S-au încercat parole de la adresa 10.20.30.40. Ținta a fost PC01; contul „popescu”.", "a încercat parole de la adresa 10.20.30.40", @"net use \\NAS-SEDIU\doc /user:MINISTERUL\ionescu.d; http://portalintern/x; AA-BB-CC-DD-EE-02");
        f1.ContradictingEvidence.Add("Aceeași adresă (10.20.30.40) este a stației LAB-WS02;");
        f1.Limitations.Add("Nu se știe cine a stat la PC01.");
        f1.RecommendedNextSteps.Add("Întrebați-l pe popescu, contul din PC01_log.txt.");
        var f2 = Of(2, "georgescu", "Suport amovibil fără aprobare", "Suportul SN77AB1234 a fost folosit. Registru: 12 (tip USB, nivel secret de serviciu, atribuit Dragomir Ion, zona nespecificată).", "a conectat suportul amovibil „SN77AB1234”",
            "Seria AA00000000000489, volum 1A2B3C4D, CV_dragomir.docx, contul georges…");
        f2.AlternativeExplanations.Add("Suportul poate fi al lui Dragomir.");
        f2.Limitations.Add("Registru: 12 (tip USB, nivel secret de serviciu, atribuit Dragomir Ion, zona nespecificată).");
        f2.MissingEvidence.Add("Jurnalul srv-dc1.minister.local lipsește.");
        r.Findings.AddRange([f1, f2]);
        r.Gaps.Add(new EvidenceGap("Security.evtx de pe LAB-WS02", EvidenceStatus.NotAvailable, "stația LAB-WS02 (192.168.77.5) nu a răspuns", "nu se vede activitatea contului popescu", "export manual de pe PC01", "Posibil"));
        return r;
    }

    /// <summary>The text of a PDF as another program reads it; null when this machine has no pdftotext (then the lines the report says it printed are checked).</summary>
    private static string? Run(string tool, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start)!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return text;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    private sealed record Outputs(string Printed, string Footer, string? PdfText, string Title, string? PdfInfo, string PdfBytes, string Csv, string PdfName, string CsvName, PiiMasker OfPdf, PiiMasker OfCsv)
    {
        public IEnumerable<(string Where, string Text)> All =>
        [
            ("rândurile tipărite", Printed), ("subsolul", Footer), ("textul PDF-ului", PdfText ?? ""), ("titlul din proprietățile PDF-ului", Title), ("proprietățile PDF-ului", PdfInfo ?? ""), ("octeții PDF-ului", PdfBytes), ("CSV", Csv),
            ("numele PDF-ului", PdfName), ("numele CSV-ului", CsvName),
        ];
    }

    private Outputs Write(InvestigationResult r, ReportAudience audience = ReportAudience.Everything)
    {
        const string account = "operator.secret";
        string pdf = Path.Combine(_root, "masked.pdf"), csv = Path.Combine(_root, "masked.csv"), printed = "", footer = "";
        var ofPdf = InvestigationMasking.MaskerFor(r, account);
        InvestigationReportPdf.TextObserver.Value = t => printed = t;
        ReportFooter.Observer.Value = (_, t) => footer += t + "\n";
        try { InvestigationReportPdf.Write(r, pdf, ofPdf.User(account), audience: audience, masker: ofPdf); }
        finally { InvestigationReportPdf.TextObserver.Value = null; ReportFooter.Observer.Value = null; }
        var ofCsv = InvestigationMasking.MaskerFor(r, account);
        TimelineCsv.Write(csv, r.Timeline.Select(ofCsv.Mask).ToList());
        return new(printed, footer, Run("pdftotext", "-enc", "UTF-8", "-layout", pdf, "-"), PdfInfoTests.Of(File.ReadAllBytes(pdf)).Title, Run("pdfinfo", "-enc", "UTF-8", pdf), Encoding.Latin1.GetString(File.ReadAllBytes(pdf)), File.ReadAllText(csv),
            InvestigationMasking.FileName(ofPdf, r.Case.Info, "Raport_", "_mascat.pdf"), InvestigationMasking.FileName(ofCsv, r.Case.Info, "Cronologie_", "_mascata.csv"), ofPdf, ofCsv);
    }

    [Theory]
    [InlineData(ReportAudience.Everything)]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Legal)]
    public void No_planted_identifier_is_left_in_the_masked_report_or_in_the_masked_timeline(ReportAudience audience)
    {
        var o = Write(Case(), audience);
        Assert.True(o.Printed.Length > 500 && o.Footer.Contains("Marcaj:"), "raportul nu a fost citit");
        Assert.StartsWith("Raport de investigație — ", o.Title);
        Assert.Contains(o.Title, o.Printed);
        if (o.PdfText is { } read) Assert.Contains("CASE-Statie-1-20261222-101500", Regex.Replace(read, @"\s+", " "));
        var left = new List<string>();
        foreach (var (where, text) in o.All)
        {
            // a line can be broken in the middle of a name by the layout of the page
            var whole = Regex.Replace(text, @"\s+", " ");
            var joined = Regex.Replace(text, @"\s+", "");
            foreach (var (kind, secret) in Planted)
                if (whole.Contains(secret, StringComparison.OrdinalIgnoreCase) || secret.Length >= 8 && joined.Contains(secret, StringComparison.OrdinalIgnoreCase))
                {
                    var i = whole.IndexOf(secret, StringComparison.OrdinalIgnoreCase);
                    left.Add($"{where}: {kind} „{secret}”: {(i < 0 ? "(rupt între rânduri)" : whole[Math.Max(0, i - 60)..Math.Min(whole.Length, i + secret.Length + 40)])}");
                }
        }
        Assert.True(left.Count == 0, string.Join("\n", left));
    }

    [Fact]
    public void The_same_thing_has_the_same_pseudonym_in_the_report_in_the_timeline_and_in_the_file_name()
    {
        var o = Write(Case());
        var inPdf = o.OfPdf.Entries.ToDictionary(e => (e.Category, e.Original.ToUpperInvariant()), e => e.Pseudonym);
        foreach (var e in o.OfCsv.Entries) Assert.Equal(e.Pseudonym, inPdf[(e.Category, e.Original.ToUpperInvariant())]);
        Assert.Equal("Raport_CASE-Statie-1-20261222-101500_mascat.pdf", o.PdfName);
        Assert.Equal("Cronologie_CASE-Statie-1-20261222-101500_mascata.csv", o.CsvName);
        var ip = o.OfCsv.Mask("10.20.30.40");
        Assert.StartsWith("IP-", ip);
        Assert.Contains($"S-au încercat parole de la adresa {ip}. Ținta a fost Statie-1", Regex.Replace(o.Printed, @"\s+", " "));
        Assert.Contains($"de la {ip}.", o.Csv);
    }

    [Fact]
    public void The_words_that_name_nobody_stay_readable()
    {
        var o = Write(Case());
        var text = Regex.Replace(o.Printed + " " + o.Csv, @"\s+", " ");
        var missing = new[] { "S-au încercat parole de la adresa", "Suport amovibil fără aprobare", "nivel secret de serviciu", "Ținta a fost", "Întrebați-l pe", "Autentificare", "a fost copiat pe", "Suport conectat", "zona nespecificată", "F-1001", "Marcaj: Nesecret, exemplarul 1", "atribuit Utilizator-" }
            .Where(words => !(text + " " + o.Footer).Contains(words)).ToList();
        Assert.True(missing.Count == 0, "lipsesc: " + string.Join(" | ", missing));
    }
}
