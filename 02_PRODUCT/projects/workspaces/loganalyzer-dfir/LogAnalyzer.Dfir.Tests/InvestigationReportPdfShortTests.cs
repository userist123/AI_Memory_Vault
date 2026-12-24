using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The words of the short report (T5-1): what a reader who is not a specialist cannot use is replaced or sent to the full report, and nothing is left out in silence. Synthetic data only.</summary>
public sealed class InvestigationReportPdfShortTests
{
    private static Finding F(string id, string rule = "CFG-SMB1", Severity sev = Severity.Medium, string title = "Titlu", params string[] steps)
    {
        var f = new Finding
        {
            FindingId = id, RuleId = rule, Title = title, Description = "", Severity = sev, Classification = Classification.Direct, Confidence = Confidence.High,
            FirstSeenUtc = new DateTimeOffset(2026, 11, 6, 13, 5, 0, TimeSpan.Zero), LastSeenUtc = new DateTimeOffset(2026, 11, 6, 13, 5, 0, TimeSpan.Zero),
            SupportingEvidence = [new EvidenceRef("EV-000001", "EventRecordID=7", "x", "ab", "q", "EVTX TimeCreated", "Security")],
            Verification = new FindingVerification(StandardState.Supported, "test"),
        };
        f.RecommendedNextSteps.AddRange(steps);
        return f;
    }

    private static string Tell(Finding f) => "Povestea " + f.FindingId + ".";

    [Theory]
    [InlineData("Verificați programul indicat (hash, semnătură).", "Verificați programul indicat.")]
    [InlineData("Porniți protecția procesului LSA (RunAsPPL), apoi reporniți calculatorul.", "Porniți protecția procesului LSA, apoi reporniți calculatorul.")]
    [InlineData("RustDesk scrie decalajul față de UTC pe fiecare rând.", "RustDesk scrie decalajul față de UTC pe fiecare rând.")]
    [InlineData("Prima urmă este de la 2026-11-11 10:46 (UTC 08:46).", "Prima urmă este de la 2026-11-11 10:46 (UTC 08:46).")]
    [InlineData("Porniți criptarea discului (BitLocker) și/sau păstrați cheia de recuperare.", "Porniți criptarea discului (BitLocker) și/sau păstrați cheia de recuperare.")]
    [InlineData(@"Rulați reg query ""HKLM\SYSTEM\Select"".", "")]
    [InlineData("Comparați SHA-256 cu cel din evidență.", "")]
    [InlineData("Dezactivați contul Guest cu net user Guest /active:no.", "")]
    [InlineData("Setați AlwaysInstallElevated la 0.", "")]
    [InlineData(@"Verificați C:\Users\user\a.exe.", "")]
    public void A_sentence_is_kept_without_its_technical_brackets_or_not_at_all(string text, string expected) => Assert.Equal(expected, InvestigationReportPdfShort.PlainOrEmpty(text));

    [Fact]
    public void A_step_that_is_a_command_becomes_the_general_measure_and_a_step_that_names_a_finding_gives_its_number()
    {
        foreach (var rule in new[] { "CFG-AUDIT-LOGON", "CFG-PSV2", "CFG-ALWAYSINSTALLELEVATED", "CFG-AUDIT-PROCESS" })
        {
            Assert.True(InvestigationReportPdfShort.IsTechnical(OwnerActions.ForRule(rule)!), rule);
            Assert.Equal(InvestigationReportPdfShort.SpecialistMeasure, InvestigationReportPdfShort.MeasureFor(F("F-0001", rule)));
        }
        Assert.Equal(OwnerActions.ForRule("CFG-DEFENDER-EXCL"), InvestigationReportPdfShort.MeasureFor(F("F-0001", "CFG-DEFENDER-EXCL")));
        var other = F("F-0016", title: "Ce a urmat după conectare");
        Assert.Equal("Verificați și constatarea F-0016.", InvestigationReportPdfShort.MeasureFor(F("F-0001", steps: "Verificați și constatarea „Ce a urmat după conectare”."), InvestigationReportPdfShort.NumbersOfTitles([other])));
    }

    [Fact]
    public void Each_measure_is_listed_once_with_every_finding_it_is_about_and_the_general_ones_close_the_list()
    {
        var a = F("F-0001", steps: "Întrebați utilizatorul.");
        var b = F("F-0002", steps: "Întrebați utilizatorul.");
        var c = F("F-0003", steps: "Cereți suportul.");
        var list = InvestigationReportPdfShort.Measures(["Reconstituiți fiecare pas. (F-0009)", "Întrebați utilizatorul. (F-0001, F-0002)", "Reluați analiza."], [new(a, [a, b]), new(c, [c])]);
        Assert.Equal(["Reconstituiți fiecare pas. (F-0009)", "Întrebați utilizatorul. (F-0001, F-0002)", "Cereți suportul. (F-0003)", "Reluați analiza."], list.Select(m => m.Line));
    }

    [Fact]
    public void A_card_keeps_every_member_of_the_group_and_everything_that_contradicts_it()
    {
        var members = Enumerable.Range(1, 9).Select(i => F($"F-{i:0000}")).ToList();
        members[7].ContradictingEvidence.Add("Jurnalul arată altă oră.");
        members[8].ContradictingEvidence.Add(@"Valoarea HKLM\SOFTWARE\X este 0.");
        var lines = InvestigationReportPdfShort.CardLines(new(members[0], members), TimeZoneInfo.Utc, Tell);
        var text = string.Join("\n", lines);
        Assert.All(members, m => Assert.Contains(m.FindingId, text));
        Assert.Contains("Contrazice: Jurnalul arată altă oră.", lines);
        Assert.Contains(lines, l => l.StartsWith("Contrazice: o altă probă din caz", StringComparison.Ordinal));
        Assert.DoesNotContain("HKLM", text);
        Assert.DoesNotContain("EV-000001", text);
        var rest = string.Join("\n", InvestigationReportPdfShort.RestLines(new(members[0], members), Tell));
        Assert.All(members, m => Assert.Contains(m.FindingId, rest));
        Assert.Contains("Contrazice: Jurnalul arată altă oră.", rest);
    }

    [Theory]
    [InlineData(@"pune într-o arhivă „$env:USERPROFILE\Documents\Proiect-Demo” scrisă ca „E:\copie.zip”", @"pune într-o arhivă „Documents\Proiect-Demo” (din profilul utilizatorului) scrisă ca „E:\copie.zip”")]
    [InlineData("copiază „%TEMP%\\a.zip” către „E:”", "copiază „a.zip” (din folderul temporar) către „E:”")]
    [InlineData("pune într-o arhivă „$env:USERPROFILE”", "pune într-o arhivă profilul utilizatorului")]
    [InlineData("copiază „$env:NECUNOSCUT\\a.txt”", "copiază „$env:NECUNOSCUT\\a.txt”")]   // a variable whose folder is not known stays as it was written
    public void A_folder_named_with_a_variable_is_told_in_words(string text, string expected) => Assert.Equal(expected, InvestigationReportPdfShort.FoldersInWords(text));

    [Fact]
    public void Missing_sources_say_what_is_not_known_and_the_technical_ones_are_counted()
    {
        EvidenceGap Gap(string name, string impact) => new(name, EvidenceStatus.NotAvailable, "motiv", impact, "", "");
        var lines = InvestigationReportPdfShort.GapLines([Gap("Cameră și microfon", "Nu se știe ce programe au folosit camera."), Gap("ShimCache", "Fără listă ShimCache."), Gap("BAM", "Ultima execuție nu este disponibilă din BAM.")]);
        Assert.Equal("Cameră și microfon: nu se știe ce programe au folosit camera.", lines[0]);
        Assert.StartsWith("Încă 2 surse tehnice", lines[1]);
        Assert.Equal(2, lines.Count);
        // page 1: the number stays, the technical reasons do not
        Assert.Equal("7 surse lipsă sau incomplete: ce nu se știe din cauza lor este în secțiunea „Surse lipsă sau incomplete”.", InvestigationReportPdfShort.NotCheckedLine("7 surse lipsă sau incomplete: BAM — cheia lipsește din hive; și încă 6.", []));
        Assert.Equal("9 verificări sunt nedeterminate.", InvestigationReportPdfShort.NotCheckedLine("9 verificări sunt nedeterminate.", []));
    }

    [Fact]
    public void Every_check_for_hidden_traces_is_told_seen_not_seen_or_not_checked_without_its_code()
    {
        AntiForensicCheck C(int i, AntiForensicResult r) => new($"AF{i:00}", "Goluri în RecordID", "T1070.001", r, "motiv", []);
        var lines = InvestigationReportPdfShort.HiddenTraceLines(Enumerable.Range(1, 16).Select(i => C(i, i <= 3 ? AntiForensicResult.Detected : i <= 7 ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined)).ToList());
        Assert.Equal(3, lines.Count(l => l.StartsWith("Urmă observată: ", StringComparison.Ordinal)));
        Assert.Contains(lines, l => l.StartsWith("Căutate și negăsite (4): ", StringComparison.Ordinal) && l.Split(';').Length == 4);
        Assert.Contains(lines, l => l.StartsWith("Nu s-au putut verifica (9), ", StringComparison.Ordinal) && l.Split(';').Length == 9);
        Assert.All(lines, l => Assert.DoesNotMatch(@"\bAF\d|\bT\d{4}|RecordID", l));
        Assert.Contains("„curat”", lines[^1]);
    }
}
