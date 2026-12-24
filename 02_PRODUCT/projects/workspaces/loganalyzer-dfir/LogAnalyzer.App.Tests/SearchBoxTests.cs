using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The search box of the window: Enter did nothing, and the text silently filtered „Jurnale Windows” („0 din 0”) also after another case was opened. Over a real working database; the
/// thread of the test is the window.
/// </summary>
[Collection(GlobalStateCollection.Name)]     // one test switches the language level
public sealed class SearchBoxTests : IDisposable
{
    private readonly GapsTestKit _kit = new();
    private readonly BlockingCollection<Action> _window = [];
    private readonly DatabaseService _db;
    private readonly MainViewModel _vm;

    public SearchBoxTests()
    {
        _db = new DatabaseService(Path.Combine(_kit.Dir, "db"), [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        _db.InitializeDatabase();
        _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        Set("_databaseService", _db);
        Set("_toWindow", (Action<Action>)_window.Add);
        Set("_mitreMatrixEngine", new MitreMatrixCoverageEngine());
        Set("_licenseRights", MainViewModel.RightsFrom(null));
        foreach (var text in new[] { "_searchText", "_searchEventsText", "_searchArtifactsText", "_filterEventId", "_workspaceCaseId", "_caseRegistryEmptyText", "_ruleCatalogOf", "_statusMessage", "_pageNotice" }) Set(text, "");
        Set("_filterTimeframePreset", "Toate");
        Set("_selectedRegistryCategory", "Toate Cheile");
        foreach (var shown in new[] { "_filterCritical", "_filterHigh", "_filterMedium", "_filterInfo" }) Set(shown, true);
        foreach (var page in new[] { "_evtxCurrentPage", "_evtxTotalPages", "_registryCurrentPage", "_registryTotalPages", "_timelineCurrentPage", "_timelineTotalPages" }) Set(page, 1);
        Set("_workbenchRules", new List<WorkbenchRule> { new("Pornire cmd", 0, "pornire_cmd", "title: Pornire cmd\ndetection: whoami") });
        Set("<Investigation>k__BackingField", new InvestigationViewModel());
        Set("<SelectedEventProperties>k__BackingField", new ObservableCollection<KeyValuePair<string, string>>());
        (_vm.Events, _vm.RegistryArtifacts, _vm.TimelineItems, _vm.DetectedIssues, _vm.MitreTacticColumns) = (new(), new(), new(), new(), new ObservableCollection<MitreTacticColumn>());
        _vm.SelectedTabIndex = 22;

        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        _db.SaveEvents(Enumerable.Range(0, 300).Select(i => new ParsedEvent
        {
            EventId = 4688, TimeCreated = at.AddMinutes(i), Level = i % 2 == 0 ? "Information" : "Verbose", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC",
            Message = i % 10 == 0 ? $"pornit whoami.exe {i}" : $"altceva {i}",
        }));
        _db.SaveRegistryArtifacts([new() { Category = "Persistență", KeyPath = @"SOFTWARE\Microsoft\Windows\Run", ValueName = "whoami", ValueData = @"C:\x.exe", HiveType = "SOFTWARE" },
            new() { Category = "Persistență", KeyPath = @"SOFTWARE\Microsoft\Windows\Run", ValueName = "alt", ValueData = @"C:\y.exe", HiveType = "SOFTWARE" }]);
    }

    public void Dispose() => _kit.Dispose();

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);

    private void HandleUntil(Func<bool> done)
    {
        while (!done())
        {
            Assert.True(_window.TryTake(out var action, TimeSpan.FromSeconds(30)), $"nothing more reached the window; it shows: {_vm.SearchAnswer?.Title} {_vm.StatusMessage}");
            WithoutDetails(action!);
        }
    }

    /// <summary>The details of a chosen row are written through Application.Current, which a test does not have; the row is chosen before that.</summary>
    private static void WithoutDetails(Action choose)
    {
        try { choose(); }
        catch (Exception ex) when (ex is NullReferenceException or TypeInitializationException && ex.StackTrace?.Contains("UpdateInspector", StringComparison.Ordinal) == true) { }
    }

    private void HandleWhatComesWithin(int milliseconds)
    {
        while (_window.TryTake(out var action, milliseconds)) action();
    }

    private SearchAnswer SearchFor(string text)
    {
        _vm.SearchText = text;
        _vm.SearchCommand.Execute(null);
        HandleUntil(() => _vm.SearchAnswer is { } a && a.Title != MainViewModel.SearchingText);
        return _vm.SearchAnswer!;
    }

    private static SearchHit Hit(SearchAnswer answer, SearchPlace place) => answer.Groups.SelectMany(g => g.Hits).First(h => h.Place == place);

    private InvestigationResult OpenCase()
    {
        var result = new InvestigationResult { Case = _kit.Case(_kit.File("a.bin", "alpha")) };
        result.Findings.Add(new Finding { FindingId = "F-0001", RuleId = "R", Title = "Program de administrare pornit", Description = "S-a pornit whoami", Severity = Severity.Medium, Classification = Classification.Candidate });
        result.Findings.Add(new Finding { FindingId = "F-0002", RuleId = "R", Title = "Altceva", Description = "nimic", Severity = Severity.Low, Classification = Classification.Candidate });
        foreach (var what in new[] { "prima instalare", "ultima conectare" })
            result.Timeline.Add(new TimelineEvent { Time = Timestamp.Unknown(), Source = "USB", EvidenceId = "EV-1", Summary = $"USB SanDisk Whoami (AA0099): {what}" });
        result.Identity = new IdentityReport();
        result.Identity.Identities.Add(new IdentityRecord { Key = "k1", Names = [new IdentityName("whoami.user", "LAB", "", "")], Hosts = ["LAB-PC"] });
        typeof(InvestigationViewModel).GetField("_result", Hidden)!.SetValue(_vm.Investigation, result);
        return result;
    }

    [Fact]
    public void A_clients_word_finds_the_other_names_of_the_same_thing_also_in_the_timeline_of_the_case()
    {
        var result = OpenCase();
        result.Findings.Add(new Finding { FindingId = "F-0003", RuleId = "R", Title = "Fișiere șterse", Description = "d", Severity = Severity.Low, Classification = Classification.Candidate });
        result.Timeline.Add(new TimelineEvent { Time = Timestamp.Unknown(), Source = "USN", EvidenceId = "EV-2", Summary = "File deleted: raport.docx" });
        var answer = SearchFor("stergere");
        Assert.Equal("F-0003 · Fișiere șterse", Hit(answer, SearchPlace.Finding).Title);
        Assert.Equal("delet", Hit(answer, SearchPlace.Timeline).Target);
        Assert.Contains("S-au căutat și formele „șters”", answer.Note);
    }

    /// <summary>R20B-2: the rules may end between the question and the answer; the alerts they bring were not searched, and the answer says it.</summary>
    [Fact]
    public void Alerts_that_came_after_the_question_are_said_to_be_missing_from_the_answer()
    {
        _vm.AlertsNotLoaded = MainViewModel.RulesRunning;
        _vm.SearchText = "whoami";
        _vm.SearchCommand.Execute(null);
        _vm.DetectedIssues.Add(new DetectedIssue { Title = "Alertă nouă", Explanation = "s-a văzut whoami" });
        _vm.AlertsNotLoaded = "";
        HandleUntil(() => _vm.SearchAnswer is { } a && a.Title != MainViewModel.SearchingText);
        Assert.DoesNotContain(_vm.SearchAnswer!.Groups, g => g.Hits.Any(h => h.Place == SearchPlace.Alert));
        Assert.EndsWith(MainViewModel.AlertsCameLater, _vm.SearchAnswer.Note);

        Assert.Equal("Alertă nouă", Hit(SearchFor("whoami"), SearchPlace.Alert).Title);
        Assert.DoesNotContain(MainViewModel.AlertsCameLater, _vm.SearchAnswer.Note);

        _vm.AlertsNotLoaded = MainViewModel.RulesRunning;     // still running when the answer comes
        Assert.EndsWith(MainViewModel.RulesRunning, SearchFor("whoami").Note);
    }

    [Fact]
    public void Typing_filters_no_page_and_reads_nothing()
    {
        _vm.SearchText = "whoami";
        HandleWhatComesWithin(700);                                     // longer than the pause after which the page used to be filtered
        Assert.Equal(("", ""), (_vm.SearchEventsText, _vm.SearchArtifactsText));
        Assert.Empty(_vm.Events);
        Assert.False(_vm.IsSearchOpen);
    }

    [Fact]
    public void Enter_lists_what_was_found_group_by_group_with_the_number_of_each()
    {
        OpenCase();
        _vm.DetectedIssues.Add(new DetectedIssue { Title = "F-0001 · Program de administrare pornit", Explanation = "whoami" });     // the finding again, as the alert pages show it
        _vm.DetectedIssues.Add(new DetectedIssue { Title = "Alertă din monitorizare", Explanation = "s-a văzut whoami" });
        var answer = SearchFor("  WhoAmI ");
        Assert.True(_vm.IsSearchOpen);
        Assert.Equal("Rezultate pentru „WhoAmI”", answer.Title);
        // T11-1: the alerts first, so that a calming finding is never the answer beside them; then what the case holds. What is of the files loaded beside it says so
        Assert.Equal(["Alerte, din fișierele încărcate, nu din caz: 1", "Constatările cazului deschis: 1", "Stick-uri și discuri USB din caz: 1", "Conturi din caz: 1",
            "Evenimente din jurnalele Windows, din fișierele încărcate, nu din caz: 30 (mai jos primele 20)", "Artefacte de registru, din fișierele încărcate, nu din caz: 1", "Reguli de detecție: 1", "Cronologia cazului deschis: 2"], answer.Groups.Select(g => g.Title));
        Assert.Contains("artefacte de registru (toate din fișierele încărcate, nu din caz); constatările", answer.Note);
        Assert.Equal(21, answer.Groups[4].Hits.Count);                  // twenty events and the line that shows all of them
        Assert.Equal("Arată toate cele 30 de evenimente în „Jurnale Windows (EVTX)”", answer.Groups[4].Hits[^1].Title);
        Assert.Contains("EID 4688", answer.Groups[4].Hits[0].Detail);
        Assert.Equal("Alertă din monitorizare", Hit(answer, SearchPlace.Alert).Title);
        Assert.Contains("În cronologia cazului s-a căutat în descrierea, calea și adresa rândurilor, nu în conținutul fișierelor.", answer.Note);
    }

    [Fact]
    public void The_list_says_of_which_case_the_events_are_when_it_is_not_the_open_one_and_nothing_when_it_is()
    {
        var open = OpenCase().Case!.Info.CaseId;
        Set("_workspaceCaseId", open);
        Assert.Contains("Evenimente din jurnalele Windows: 30 (mai jos primele 20)", SearchFor("whoami").Groups.Select(g => g.Title));
        Set("_workspaceCaseId", "CAZ-VECHI");
        Assert.Contains("Artefacte de registru, din cazul CAZ-VECHI, nu din cel deschis: 1", SearchFor("whoami").Groups.Select(g => g.Title));
        // the pages kept the rows of a case from before the application was started again
        Set("_workspaceCaseId", "");
        _db.KeepOrigin(new DataOrigin(open, ""));
        Assert.Contains("Artefacte de registru: 1", SearchFor("whoami").Groups.Select(g => g.Title));
    }

    [Fact]
    public void A_line_that_does_not_show_the_text_says_where_it_was_found()
    {
        var result = OpenCase();
        result.Findings[1].SupportingEvidence.Add(new EvidenceRef("EV-7", "", "") { Quote = "C:\\Program Files\\AnyDesk\\AnyDesk.exe" });
        _db.SaveEvents([new ParsedEvent
        {
            EventId = 1, TimeCreated = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), Level = "Information", ProviderName = "Microsoft-Windows-Sysmon", MachineName = "LAB-PC", Message = "Process Create",
            XmlData = "<Event><System><EventID>1</EventID></System><EventData><Data Name='Image'>C:\\Windows\\cmd.exe</Data><Data Name='ParentImage'>C:\\Office\\WINWORD.EXE</Data></EventData></Event>",
        }]);
        var finding = Hit(SearchFor("anydesk"), SearchPlace.Finding);
        Assert.StartsWith("F-0002", finding.Title);
        Assert.Equal("Găsit în dovada EV-7: C:\\Program Files\\AnyDesk\\AnyDesk.exe", finding.Found);
        var line = Hit(SearchFor("winword"), SearchPlace.Event);
        Assert.Equal("Găsit în câmpul „ParentImage”: C:\\Office\\WINWORD.EXE", line.Found);
        Assert.EndsWith(line.Found, line.ToString());                   // read aloud too
        Assert.Equal("", Hit(SearchFor("administrare"), SearchPlace.Finding).Found);    // the line shows it
        Assert.Equal("Găsit în datele valorii: C:\\y.exe", Hit(SearchFor("y.exe"), SearchPlace.Registry).Found);
        var panel = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "Controls", "SearchResultsPanel.xaml"));
        Assert.Contains(panel.Descendants(), t => t.Name.LocalName == "TextBlock" && (string?)t.Attribute("Text") == "{Binding Found}");
    }

    [Fact]
    public void Nothing_found_names_what_was_searched_and_what_was_not()
    {
        var answer = SearchFor("nu există așa ceva");
        Assert.Empty(answer.Groups);
        Assert.Equal("Nimic găsit pentru „nu există așa ceva” în evenimentele din jurnalele Windows (textul, numărul, sursa, stația și câmpurile lor), alerte, artefacte de registru; pagini și reguli.", answer.Title);
        Assert.EndsWith("S-a căutat ce are toate cuvintele: „nu”, „există”, „așa”, „ceva”. Nu este deschis niciun caz, deci nu s-a căutat în constatări, stick-uri și conturi.", answer.Note);
        OpenCase();
        Assert.Contains("constatările, stick-urile și conturile cazului deschis", SearchFor("nu există așa ceva").Title);
    }

    [Fact]
    public void An_event_of_the_list_opens_on_its_page_which_says_that_it_is_filtered_and_can_show_all()
    {
        _vm.FilterInfo = false;                                         // the page would hide the event
        _vm.EvtxOrder = new EventOrder(EventColumn.EventId, false);
        var answer = SearchFor("whoami");
        var hit = answer.Groups[0].Hits[3];
        _vm.SearchText = "alt text, scris între timp";                   // the list still answers the one before
        _vm.OpenSearchResultCommand.Execute(hit);
        HandleUntil(() => _vm.SelectedEvent is not null);
        Assert.Equal((1, false), (_vm.SelectedTabIndex, _vm.IsSearchOpen));
        Assert.Equal(((ParsedEvent)hit.Target!).Message, _vm.SelectedEvent!.Message);
        Assert.Equal(("whoami", 30, true), (_vm.SearchEventsText, _vm.Events.Count, _vm.FilterInfo));
        Assert.Equal("Rândurile 1-30 din 30", _vm.EvtxRowsText);
        Assert.Equal("Pagina arată numai rândurile care conțin „whoami”, din căutarea de sus.", _vm.SearchFilterLine);
        _vm.SelectedTabIndex = 3;
        Assert.Equal("", _vm.SearchFilterLine);                         // a page the search did not filter says nothing
        _vm.SelectedTabIndex = 1;
        _vm.RemoveSearchFilterCommand.Execute(null);
        HandleUntil(() => _vm.Events.Count == 100);
        Assert.Equal(("", ""), (_vm.SearchEventsText, _vm.SearchFilterLine));
        Assert.Equal("Rândurile 1-100 din 300", _vm.EvtxRowsText);
    }

    /// <summary>T11-1: the page shows the rows the list counted, found by words; the filter a person writes there himself stays exact, and an exported table holds the same rows.</summary>
    [Fact]
    public void The_page_opened_from_a_search_by_words_shows_the_rows_that_were_counted()
    {
        _db.SaveEvents([new ParsedEvent { EventId = 104, TimeCreated = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc), Level = "Information", ProviderName = "Microsoft-Windows-Eventlog", MachineName = "LAB-PC", Message = "The System log file was cleared." }]);
        var answer = SearchFor("jurnal golit");
        Assert.Equal("Arată evenimentul în „Jurnale Windows (EVTX)”", Hit(answer, SearchPlace.AllEvents).Title);
        _vm.OpenSearchResultCommand.Execute(Hit(answer, SearchPlace.AllEvents));
        Assert.StartsWith("Pagina arată toate evenimentele care conțin „jurnal golit” (toate cuvintele, în orice ordine);", _vm.StatusMessage);
        HandleUntil(() => _vm.EvtxRowsText == "Rândurile 1-1 din 1");
        Assert.Equal(104, Assert.Single(_vm.Events).EventId);
        Assert.Equal("Pagina arată numai rândurile care conțin „jurnal golit” (toate cuvintele, în orice ordine), din căutarea de sus.", _vm.SearchFilterLine);
        _vm.SearchEventsText = "golit jurnal";                          // written on the page: this text and nothing else
        _vm.EvtxCurrentPage = 2;
        HandleUntil(() => _vm.Events.Count == 0);
        Assert.Equal("", _vm.SearchFilterLine);
    }

    [Fact]
    public void A_registry_artefact_opens_on_its_page_selected()
    {
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Registry));
        HandleUntil(() => _vm.SelectedArtifact is not null);
        Assert.Equal((2, "whoami", 1), (_vm.SelectedTabIndex, _vm.SelectedArtifact!.ValueName, _vm.RegistryArtifacts.Count));
        Assert.Contains("„whoami”", _vm.SearchFilterLine);
        _vm.RemoveSearchFilterCommand.Execute(null);
        HandleUntil(() => _vm.RegistryArtifacts.Count == 2);
        Assert.Equal("", _vm.SearchFilterLine);
    }

    [Fact]
    public void What_was_found_in_the_case_opens_in_its_section()
    {
        var result = OpenCase();
        var alert = new DetectedIssue { Title = "Alertă din monitorizare", Explanation = "s-a văzut whoami" };
        _vm.DetectedIssues.Add(alert);
        var sections = new List<string>();
        var rows = new List<object>();
        _vm.OpenCaseSection = sections.Add;
        _vm.ShowFoundRow = rows.Add;                                    // the view scrolls to the row and puts the keyboard on it
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Finding));
        Assert.Same(result.Findings[0], _vm.Investigation.SelectedFinding);
        Assert.NotNull(_vm.Investigation.SelectedCard);                 // its sheet, under the table
        Assert.Same(result.Findings[0], Assert.Single(rows));
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Stick));
        Assert.Equal("AA0099", _vm.Investigation.TimelineFilter);
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Account));
        Assert.Same(result.Identity!.Identities[0], _vm.Investigation.SelectedIdentity);
        Assert.Equal((16, true), (_vm.SelectedTabIndex, _vm.Investigation.ShowAllSections));
        Assert.Equal(["Constatări", "Cronologie", "Identități"], sections);
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Rule));
        Assert.Equal((3, "Pornire cmd"), (_vm.SelectedTabIndex, _vm.SelectedWorkbenchRule!.RuleName));
        var line = Hit(SearchFor("whoami"), SearchPlace.Alert);
        WithoutDetails(() => _vm.OpenSearchResultCommand.Execute(line));
        Assert.Same(alert, _vm.SelectedIssue);
        Assert.Same(alert, rows[^1]);
        Assert.Equal(2, rows.Count);
    }

    /// <summary>At „Simplu” the page of the alerts is not in the menu: the search left the reader on a page he could not come back to, Ctrl+K switched the level.</summary>
    [Theory]
    [InlineData(SearchPlace.Alert, 3)]
    [InlineData(SearchPlace.Rule, 3)]
    [InlineData(SearchPlace.AllEvents, 1)]
    [InlineData(SearchPlace.AllRegistry, 2)]
    public void A_result_on_a_page_of_the_expert_level_switches_to_it_as_the_quick_jump_does(SearchPlace place, int tab)
    {
        Set("_languagePreferences", new LogAnalyzer.Dfir.Language.LanguagePreferences(Path.Combine(_kit.Dir, "level")));
        Set("<RoleProfile>k__BackingField", RoleProfiles.For(StationRole.Control, new ClassifiedEditionProfile(), LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped));
        Assert.DoesNotContain(_vm.RoleNavigation, n => n.Tab == tab);
        _vm.DetectedIssues.Add(new DetectedIssue { Title = "Alertă din monitorizare", Explanation = "s-a văzut whoami" });
        try
        {
            var line = Hit(SearchFor("whoami"), place);
            Assert.False(_vm.IsExpertLevel);
            WithoutDetails(() => _vm.OpenSearchResultCommand.Execute(line));
            Assert.Equal((tab, true, true), (_vm.SelectedTabIndex, _vm.IsExpertLevel, _vm.AdvancedPagesOpen));
        }
        finally { LogAnalyzer.Dfir.Language.LanguageLevelContext.ResetForTests(); }
    }

    [Fact]
    public void A_page_is_found_by_what_it_is_for_and_says_by_which_word()
    {
        Set("<RoleProfile>k__BackingField", RoleProfiles.For(StationRole.Control, new ClassifiedEditionProfile(), LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped));
        var custody = SearchFor("custodie").Groups.Single(g => g.Title.StartsWith("Paginile aplicației", StringComparison.Ordinal)).Hits;
        Assert.Contains(custody, h => h.Title == "Istoricul probelor" && h.Detail.StartsWith("Lanțul de custodie", StringComparison.Ordinal) && h.Found == "");
        Assert.Contains(SearchFor("parola").Groups.SelectMany(g => g.Hits), h => h.Place == SearchPlace.Page && h.Found == "Găsit după cuvântul „parolă”.");
    }

    [Fact]
    public void Another_answer_is_read_from_its_first_line()
    {
        var panel = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "Controls", "SearchResultsPanel.xaml"));
        Assert.Contains(panel.Descendants(), e => e.Name.LocalName == "ItemsControl" && ((string?)e.Attribute("ItemsSource"))?.Contains("SearchAnswer.Groups, NotifyOnTargetUpdated=True", StringComparison.Ordinal) == true);
        Assert.Contains("Groups.TargetUpdated += (_, _) => Results.ScrollToTop();", File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "Controls", "SearchResultsPanel.xaml.cs")), StringComparison.Ordinal);
    }

    /// <summary>The import, the opening of a case and the emptying of the database all empty the lists of the pages first.</summary>
    [Fact]
    public void Another_case_an_import_or_an_emptied_database_clears_the_search_and_the_filter_it_left()
    {
        _vm.OpenSearchResultCommand.Execute(Hit(SearchFor("whoami"), SearchPlace.Event));
        HandleUntil(() => _vm.SelectedEvent is not null);
        SearchFor("whoami");
        _vm.Events.Clear(); _vm.RegistryArtifacts.Clear(); _vm.DetectedIssues.Clear(); _vm.TimelineItems.Clear();
        Assert.Equal(("", "", "", false), (_vm.SearchText, _vm.SearchEventsText, _vm.SearchFilterLine, _vm.IsSearchOpen));
    }

    [Fact]
    public void A_filter_the_user_wrote_on_the_page_is_his_and_stays()
    {
        SearchFor("whoami");
        _vm.SearchEventsText = "altceva";
        _vm.SelectedTabIndex = 1;
        Assert.Equal("", _vm.SearchFilterLine);
        _vm.RegistryArtifacts.Clear();
        Assert.Equal(("", "altceva"), (_vm.SearchText, _vm.SearchEventsText));
    }

    [Fact]
    public void An_emptied_box_or_escape_closes_the_list_and_a_late_answer_does_not_open_it_again()
    {
        SearchFor("whoami");
        _vm.SearchText = "";
        Assert.False(_vm.IsSearchOpen);
        _vm.SearchText = "whoami";
        _vm.SearchCommand.Execute(null);
        _vm.CloseSearchCommand.Execute(null);
        HandleWhatComesWithin(500);
        Assert.Equal((false, null), (_vm.IsSearchOpen, _vm.SearchAnswer));
    }

    [Fact]
    public void The_box_of_the_window_searches_on_enter_and_every_line_of_the_list_opens_something()
    {
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var window = XDocument.Load(Path.Combine(AppSource.Dir(), "MainWindow.xaml"));
        var box = window.Descendants(ui + "TextBox").Single(b => ((string?)b.Attribute("Text"))?.Contains("SearchText", StringComparison.Ordinal) == true);
        Assert.Contains(box.Descendants(ui + "KeyBinding"), k => (string?)k.Attribute("Key") == "Enter" && (string?)k.Attribute("Command") == "{Binding SearchCommand}");
        Assert.Contains(box.Descendants(ui + "KeyBinding"), k => (string?)k.Attribute("Key") == "Escape" && (string?)k.Attribute("Command") == "{Binding CloseSearchCommand}");
        Assert.Single(window.Descendants(), e => e.Name.LocalName == "SearchResultsPanel");
        Assert.Single(window.Descendants(), e => e.Name.LocalName == "SearchFilterBar");
        var panel = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "Controls", "SearchResultsPanel.xaml"));
        Assert.Contains(panel.Descendants(ui + "Button"), b => ((string?)b.Attribute("Command"))?.Contains("OpenSearchResultCommand", StringComparison.Ordinal) == true && (string?)b.Attribute("CommandParameter") == "{Binding}");
    }

    [Fact]
    public void The_sections_a_result_opens_are_there_by_name()
    {
        var page = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "InvestigationView.xaml"));
        var sections = page.Descendants().Single(e => e.Name.LocalName == "TabControl" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == LogAnalyzer.UI.Views.Controls.SearchResultsPanel.CaseSections));
        foreach (var title in new[] { "Constatări", "Cronologie", "Identități" }) Assert.Single(sections.Elements(), t => (string?)t.Attribute("Header") == title);
    }

    [Fact]
    public void In_a_narrow_window_the_list_opens_with_a_box_of_its_own_and_stays_while_it_is_emptied()
    {
        _vm.OpenSearchCommand.Execute(null);
        Assert.True(_vm.IsSearchOpen);
        _vm.SearchText = "w";
        _vm.SearchText = "";
        _vm.SearchCommand.Execute(null);
        Assert.True(_vm.IsSearchOpen);
        Assert.NotEmpty(SearchFor("whoami").Groups);
        _vm.CloseSearchCommand.Execute(null);
        Assert.False(_vm.IsSearchOpen);
    }

    // ---- the headers of the table

    [Fact]
    public void A_header_orders_all_the_rows_and_a_second_click_turns_the_order_round()
    {
        _db.SaveEvents([new ParsedEvent { EventId = 9, TimeCreated = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Message = "cel mai vechi", MachineName = "A" }]);
        _vm.SelectedTabIndex = 1;
        _vm.EvtxCurrentPage = 2;
        HandleUntil(() => _vm.Events.Count > 0);
        Assert.StartsWith("100 pe pagină, de la cele mai noi. Un clic pe antetul", _vm.EvtxOrderText);
        _vm.SortEvents(EventColumn.EventId);
        HandleUntil(() => _vm.Events[0].EventId == 9);                 // it was on the last page of the log
        Assert.Equal((1, 100), (_vm.EvtxCurrentPage, _vm.Events.Count));
        Assert.StartsWith("100 pe pagină, după EID, crescător; la valori egale, întâi cele mai noi. ", _vm.EvtxOrderText);
        _vm.SortEvents(EventColumn.EventId);
        HandleUntil(() => _vm.Events[0].EventId == 4688);
        Assert.Contains("descrescător", _vm.EvtxOrderText);
        _vm.SortEvents(EventColumn.Time);
        _vm.SortEvents(EventColumn.Time);
        HandleUntil(() => _vm.Events[0].Message == "cel mai vechi");
        Assert.Contains("de la cele mai vechi", _vm.EvtxOrderText);
    }

    [Fact]
    public void The_events_of_an_alert_are_ordered_among_themselves_and_not_replaced_by_the_log()
    {
        _vm.SelectedTabIndex = 1;
        _vm.SortEvents(EventColumn.EventId);
        HandleUntil(() => _vm.Events.Count == 100);
        _vm.Events.Clear();
        _vm.Events.AddRange([new ParsedEvent { EventId = 7, MachineName = "B" }, new ParsedEvent { EventId = 5, MachineName = "A" }]);   // MainViewModel.ShowDetectionEvents
        Assert.Null(_vm.EvtxOrder);                                     // the arrow of the log's order does not stand over another list
        _vm.SortEvents(EventColumn.Station);
        HandleWhatComesWithin(300);
        Assert.Equal(["A", "B"], _vm.Events.Select(e => e.MachineName));
    }
}
