using System.Security;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The log of the Office messages (OAlerts, event 300): documents that a question of Office names (plan E7).</summary>
public sealed class OfficeAlertsTests : IDisposable
{
    private const string Provider = "Microsoft Office 16 Alerts";
    private readonly string _dir = Directory.CreateTempSubdirectory("ladfir_oalerts_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed record Record(string Xml, string ProviderName, int Id) : IEvtxRecord
    {
        public string? LogName => OfficeAlerts.Channel;
        public string? MachineName => "LAB-PC";
        public string? UserId => null;
        public int? ProcessId => 0;
        public long? RecordId => 7;
        public long? FileTime => T0.ToFileTimeUtc();
        public DateTime? TimeCreated => T0.ToLocalTime();
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(() => Xml, fields);
        public string? FormatDescription() => null;
        public void Dispose() { }
    }

    private sealed class Records(params IEvtxRecord[] records) : IEvtxReader
    {
        private readonly Queue<IEvtxRecord> _left = new(records);
        public IEvtxRecord? Read() => _left.TryDequeue(out var r) ? r : null;
        public void Dispose() { }
    }

    private static string XmlOf(params string[] strings) => "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft Office 16 Alerts'/><EventID Qualifiers='0'>300</EventID><Channel>OAlerts</Channel><Computer>LAB-PC</Computer></System>"
        + "<EventData>" + string.Concat(strings.Select(s => $"<Data>{SecurityElement.Escape(s)}</Data>")) + "</EventData></Event>";

    private TimelineEvent Row(params string[] strings) => Parsed(XmlOf(strings));

    private TimelineEvent Parsed(string xml, string provider = Provider, int id = 300)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".evtx");
        File.WriteAllBytes(path, EvtxTestLog.Of(EvtxTestLog.Records(1)));
        var sink = new ListSink();
        new EvtxParser(null, _ => new Records(new Record(xml, provider, id)), _ => throw new InvalidOperationException())
            .Parse(new EvidenceItem { EvidenceId = "EV-4", CaseId = "C", Source = "Copie", SourceType = "EventLog:Copie", StoredPath = path }, path, sink, default);
        return Assert.Single(sink.Events);
    }

    private static UserActivityReport View(params TimelineEvent[] t) => UserActivityAnalysis.Analyze(t, [new ClassifiedRoot(@"E:\Clasificat")], ["E"]);

    // ---- the ordinary cases ----

    [Fact]
    public void The_channel_is_collected_and_known() 
    {
        Assert.Contains("OAlerts", EventLogCollector.Channels);
        Assert.Equal("Jurnalul mesajelor Office", TimelineSourceNames.Title("EventLog:OAlerts"));
        Assert.True(UserActivityAnalysis.IsSource(OfficeAlerts.EventSource));
    }

    [Fact]
    public void A_question_about_a_document_is_a_row_of_the_user_activity()
    {
        var e = Row("Microsoft Word", "Doriți să salvați modificările din «Raport din mai.docx»?", "200616", "16.0.17928.20114");
        Assert.Equal(("EventLog:OAlerts", "Raport din mai.docx", ""), (e.Source, e.Path, e.Process));
        Assert.Equal("Microsoft Office 16 Alerts 300: Microsoft Word a scris în jurnalul de mesaje: „Doriți să salvați modificările din «Raport din mai.docx»?”. Arată că mesajul a fost scris în jurnal, nu că l-a văzut cineva sau ce s-a răspuns; contul nu este în înregistrare.", e.Summary);
        var view = View(e);
        var item = Assert.Single(view.Items);
        Assert.Equal(("Raport din mai.docx", "Mesaje Office (numit într-o întrebare a lui Office)", "necunoscut în sursă"), (item.Path, item.SourceLabel, item.Who));
        Assert.Contains("nu este ora deschiderii, a salvării sau a ștergerii documentului", item.TimeMeaning);
        Assert.Contains("Doriți să salvați modificările", item.Detail);
        Assert.Contains("documente numite într-o întrebare a lui Office 1)", view.Summary);
        // the reopened case has the same row from timeline.csv alone, and the kept context of the other sources is not disturbed by it
        var bare = new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Provider = e.Provider, Locator = e.Locator, Path = e.Path, Host = e.Host, Summary = e.Summary };
        Assert.Equal((item.Path, item.Detail), (View(bare).Items[0].Path, View(bare).Items[0].Detail));
        Assert.Empty(UserActivityContext.From([e], [], []).Rows);
        Assert.True(UserActivityContext.From([e], [], []).TryRestoreFields([bare]));
    }

    [Fact]
    public void Without_the_channel_the_view_says_what_it_said()
    {
        var mru = W11.Row("OfficeMRU", 1, path: @"D:\Acte\a.docx");
        Assert.DoesNotContain("întrebare", View(mru).Summary);
        Assert.DoesNotContain("întrebare", View().Summary);
        Assert.StartsWith("Activitatea utilizatorului: nicio urmă", View(Row("Microsoft Excel", "Nu mai este memorie disponibilă.")).Summary);   // a message without a document is no row of the view
    }

    [Theory]
    [InlineData("Want to save your changes to 'Buget 2026.xlsx'?", "Buget 2026.xlsx")]
    [InlineData("Do you want to save the changes you made to “Oferta.docx”?", "Oferta.docx")]
    [InlineData("„Lista.csv” este deschis de alt utilizator.", "Lista.csv")]
    [InlineData(@"C:\Users\ion.popescu\Documents\Raport anual.docx nu a putut fi deschis.", @"C:\Users\ion.popescu\Documents\Raport anual.docx")]
    [InlineData("Want to save your changes to Raport din mai.docx?", "… mai.docx")]              // no quotation marks: the beginning is not known
    [InlineData("Salvați modificările din 'Planul d'Orsay.docx'?", "… d'Orsay.docx")]
    [InlineData("Între 'Registru1' și 'Raport.docx' sunt legături.", "Raport.docx")]
    [InlineData("Changes have been made that affect the global template, Normal.dotm. Do you want to save those changes?", "")]
    [InlineData("Want to save your changes to Document1?", "")]
    [InlineData("Eroare 16.0.17928.20114 în winword.exe", "")]
    public void The_name_is_taken_as_far_as_the_text_shows_it(string text, string name)
    {
        var e = Row("Microsoft Word", text);
        Assert.Equal(name, e.Path);
        if (name.StartsWith('…')) Assert.Contains("începutul lui poate lipsi", View(e).Items[0].Detail);
    }

    [Fact]
    public void Another_provider_with_the_same_number_is_not_an_Office_message()
    {
        var e = Parsed(XmlOf("Microsoft Word", "'Raport.docx'"), "Altceva Alerts");
        Assert.Equal("", e.Path);
        Assert.DoesNotContain("jurnalul de mesaje", e.Summary);
        Assert.DoesNotContain("jurnalul de mesaje", Parsed(XmlOf("Microsoft Word", "'Raport.docx'"), Provider, 301).Summary);
        Assert.Null(OfficeAlerts.Read(Provider, 300, new Dictionary<string, string>()));
        Assert.Null(OfficeAlerts.Read(Provider, 300, (string?)null));
    }

    // ---- hostile text ----

    [Fact]
    public void A_text_of_100_KB_is_cut()
    {
        foreach (var text in new[] { new string('a', 100_000) + " 'Raport.docx'", string.Concat(Enumerable.Repeat("'a ", 33_000)), string.Concat(Enumerable.Repeat(".docx", 20_000)), "'" + new string('.', 100_000), string.Concat(Enumerable.Repeat("https://", 12_000)) })
        {
            var e = Row("Microsoft Word", text);
            Assert.True(e.Summary.Length < 1_000 && e.Path.Length < 300, $"{e.Summary.Length}, {e.Path.Length}");
        }
    }

    [Theory]
    [InlineData(@"Fișierul \\server\comun\Raport.docx nu a fost găsit.", @"\\server\comun\Raport.docx")]
    [InlineData("Nu se poate deschide https://exemplu.test/a/Raport.docx?web=1", "https://exemplu.test/a/Raport.docx")]
    public void A_share_or_a_link_stays_text_and_is_read_against_no_folder(string text, string name)
    {
        var e = Row("Microsoft Word", text);
        Assert.Equal(name, e.Path);
        Assert.False(View(e).Items[0].IsRelevant);
    }

    [Fact]
    public void A_document_of_a_removable_or_classified_place_named_in_a_text_is_no_proof_that_it_was_opened()
    {
        var item = Assert.Single(View(Row("Microsoft Word", @"Salvați modificările din „E:\Clasificat\plan.docx”?")).Items);
        Assert.Equal((@"E:\Clasificat\plan.docx", false, DriveMatch.None, ""), (item.Path, item.IsRelevant, item.Drive, item.ClassifiedRoot));
    }

    [Theory]
    [InlineData("Salvați modificările din „Raport\r\nfinal.docx”?")]
    [InlineData("Salvați modificările din „Raport\u202Excod.docx”?")]
    [InlineData("Salvați „=cmd\u0007.docx”?")]
    public void Line_breaks_and_direction_marks_do_not_reach_the_screen(string text)
    {
        var e = Row("Microsoft Word", text);
        Assert.NotEqual("", e.Path);
        Assert.DoesNotContain(e.Path + e.Summary + View(e).Items[0].Detail, c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
    }

    [Fact]
    public void The_masked_report_hides_the_account_in_a_named_path()
    {
        var e = Row("Microsoft Word", @"Salvați modificările din „C:\Users\ion.popescu\Documents\Raport.docx”?");
        var masker = PiiMasker.FromTimeline([e, Sec(4624, 1, ("TargetUserName", "ion.popescu"), ("LogonType", "2"))]);
        var item = View(e).Items[0];
        foreach (var text in new[] { item.Path, item.Detail, e.Summary })
        {
            Assert.Contains("ion.popescu", text);
            Assert.DoesNotContain("popescu", masker.Mask(text));
        }
    }

    // ---- the meaning ----

    [Fact]
    public void The_details_of_the_event_say_what_it_means()
    {
        var a = ForensicEventKnowledgeService.GetAssessment(new ParsedEvent { EventId = 300, ProviderName = Provider, XmlData = XmlOf("Microsoft Word", "Salvați modificările din „Raport & anexe.docx”?"), TimeCreated = T0 });
        Assert.Equal("Mesaj al programelor Office", a.TitleRo);
        Assert.Contains("„Salvați modificările din „Raport & anexe.docx”?”", a.ThreatScenarioRo);
        Assert.Contains("Document numit: Raport & anexe.docx", a.ForensicDetailsRo);
        var meaning = new List<string>();
        Core.Services.Details.ItemMeaning.Explain(Row("Microsoft Word", "'Raport.docx'"), meaning);
        Assert.Contains(meaning, m => m.Contains("poate să nu mai existe"));
    }
}
