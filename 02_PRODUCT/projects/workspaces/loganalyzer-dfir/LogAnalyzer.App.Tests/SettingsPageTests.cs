using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Setări”: the page is in every edition, what it shows is what applies, and an ordinary account reads the security options without changing them.</summary>
[Collection("Global authentication state")]
public sealed partial class SettingsPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-settings-" + Guid.NewGuid().ToString("N"));
    private readonly bool _required = OperatorIdentity.AuthenticationRequired;
    private readonly LogAnalyzer.Dfir.Policy.IPolicyApprovalLedger? _ledger = LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger;
    private readonly SessionListeners _listeners = new();

    public SettingsPageTests()
    {
        Directory.CreateDirectory(_dir);
        AuthApp.Initialize(Path.Combine(_dir, "auth"));
    }

    public void Dispose()
    {
        try { SetSession(null); }
        finally
        {
            // whatever happened above, the tests that follow get the state they expect
            _listeners.Dispose();
            OperatorIdentity.AuthenticationRequired = _required;
            LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger = _ledger;
        }
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The session is in force before the pages are told of it; without WPF (these tests on Linux) only the telling fails.</summary>
    private static void SetSession(AuthSession? session)
    {
        try { AuthApp.SetSession(session); }
        catch (TypeInitializationException) when (!OperatingSystem.IsWindows()) { }
        Assert.Same(session, AuthApp.Session);
    }

    /// <summary>The main window as the page sees it.</summary>
    private sealed class Shell(Func<int, bool>? canStartOn = null) : ISettingsShell
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private bool _expert;
        public bool IsExpertLevel { get => _expert; set { _expert = value; PropertyChanged?.Invoke(this, new(nameof(IsExpertLevel))); PropertyChanged?.Invoke(this, new(nameof(IsSimpleLevel))); } }
        public bool IsSimpleLevel { get => !IsExpertLevel; set => IsExpertLevel = !value; }
        public bool CanStartOn(int tab) => canStartOn?.Invoke(tab) ?? true;
        public List<int> Opened { get; } = [];
        public bool OpenPage(int tab) { Opened.Add(tab); return true; }
        public int EventRules => 14;
        public string Emptied { get; set; } = "Nu s-a golit nimic.";
        public Task<string> EmptyWorkingDatabaseAsync() => Task.FromResult(Emptied);
    }

    private static AuthSession SessionOf(AuthRole role) => new("persoana", "Persoana", role, false, SignInMode.Card, new string('a', 64), "cititor", DateTimeOffset.UtcNow);
    private static IDisposable SignedIn(AuthRole role) => OperatorIdentity.Scope(SessionOf(role), authenticationRequired: true);

    private string StorePath => Path.Combine(_dir, "display.settings");
    private SettingsSources Sources(string? baseDirectory = null) => new()
    {
        ReportHeader = (out string? problem) => { problem = null; return new ReportHeaderProfile(); },
        Audit = () => new("în ordine", true, []),
        BaseDirectory = baseDirectory ?? _dir, DataDirectory = Path.Combine(_dir, "date"), CommonDirectory = Path.Combine(_dir, "comune"),
        OpenFolder = _ => null, About = () => null,
    };
    private SettingsViewModel Page(ISettingsShell shell, SettingsSources? sources = null) =>
        new(shell, new UiSettingsStore(StorePath), new AuthViewModel(), new InvestigationViewModel(), sources ?? Sources());

    private static string AppDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return Path.Combine(d.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }
    private static string Xaml(string rel) => File.ReadAllText(Path.Combine(AppDir(), rel));

    // ───────────── the page in the menu ─────────────

    [Theory]
    [InlineData(StationPosture.Standalone, AppMode.AirGapped)]
    [InlineData(StationPosture.IsolatedNetwork, AppMode.AirGapped)]
    [InlineData(StationPosture.IsolatedNetwork, AppMode.Network)]
    [InlineData(StationPosture.Internet, AppMode.Network)]
    public void The_page_is_first_under_Administrare_in_every_edition_and_needs_no_right(StationPosture module, AppMode mode)
    {
        var section = Assert.Single(ModuleCatalog.Menu(module, mode, [], _ => false), s => s.Name == "Administrare");
        Assert.Equal("Setări", section.Pages[0].Title);
        Assert.Equal(RoleProfiles.TabSettings, section.Pages[0].Tab);
        Assert.True(ModuleCatalog.CanOpenTab(RoleProfiles.TabSettings, module, _ => false, mode));
    }

    [Fact]
    public void The_gear_button_and_Ctrl_comma_open_it_and_the_last_tab_of_the_window_is_the_page()
    {
        var main = Xaml("MainWindow.xaml");
        Assert.Matches(new Regex("<Button Command=\"\\{Binding OpenSettingsCommand\\}\"[^>]*AutomationProperties.Name=\"Setări\" ToolTip=\"Setări \\(Ctrl\\+,\\)\"", RegexOptions.Singleline), main);
        Assert.Contains("<KeyBinding Key=\"OemComma\" Modifiers=\"Control\" Command=\"{Binding OpenSettingsCommand}\"/>", main);
        var tabs = Regex.Matches(main, "<TabItem><ctrl:LazyPage>.*?</ctrl:LazyPage></TabItem>", RegexOptions.Singleline);
        Assert.Contains("<views:SettingsView DataContext=\"{Binding Settings}\"/>", tabs[RoleProfiles.TabSettings].Value);
        Assert.Equal(RoleProfiles.TabLocalAccounts, tabs.Count - 1);   // the page added after the settings
    }

    [Fact]
    public void Moving_to_the_simple_level_on_the_page_itself_does_not_close_it()
    {
        var main = RoleProfiles.For(StationRole.Control, new ClassifiedEditionProfile(), AppMode.AirGapped).Navigation;
        Assert.Equal(RoleProfiles.TabSettings, AdvancedNav.TabAfterLevelChange(main, RoleProfiles.TabSettings, simple: true));
        Assert.Equal(RoleProfiles.TabHome, AdvancedNav.TabAfterLevelChange(main, 3, simple: true));
    }

    [Fact]
    public void Every_page_a_button_opens_exists_in_every_edition()
    {
        var parameters = Regex.Matches(Xaml("Views/SettingsView.xaml"), "OpenPageCommand\\}\" CommandParameter=\"(\\d+)\"").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.True(parameters.Count >= 3, "no page buttons found: the scan is broken");
        foreach (var module in new[] { StationPosture.Standalone, StationPosture.IsolatedNetwork, StationPosture.Internet })
            Assert.All(parameters, t => Assert.True(ModuleCatalog.TabExists(t, module), $"pagina {t} nu există în {module}"));
    }

    [Fact]
    public void The_quick_jump_finds_the_page_in_every_edition()
    {
        foreach (var (module, mode) in new[] { (StationPosture.Standalone, AppMode.AirGapped), (StationPosture.IsolatedNetwork, AppMode.Network), (StationPosture.Internet, AppMode.Network) })
        {
            var pages = ModuleCatalog.Menu(module, mode, [], _ => false).SelectMany(s => s.Pages).Select(p => new NavigationEntry(p.Title, p.Tab, true, ""));
            Assert.Equal(RoleProfiles.TabSettings, MainViewModel.PaletteFilter(pages, "setari")[0].Tab);
        }
    }

    /// <summary>A build proves that the page parses, not that what it is bound to exists: each binding is followed from its data context to a public property.</summary>
    [Theory]
    [InlineData("Views/SettingsView.xaml", typeof(SettingsViewModel), 55)]
    [InlineData("Views/AuthView.xaml", typeof(AuthViewModel), 40)]
    public void Every_binding_of_the_page_leads_to_a_property(string file, Type viewModel, int atLeast)
    {
        var problems = new List<string>();
        int followed = 0;
        static Type? Item(Type? t) => t?.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        Type? Follow(Type? from, string path)
        {
            foreach (var name in path.Split('.'))
            {
                if (from is null) return null;
                // „DataContext” of a page or of the window is the view model behind it
                from = name == "DataContext" ? from : from.GetProperty(name)?.PropertyType;
            }
            return from;
        }
        void Walk(XElement e, Type? context)
        {
            if (e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext") is { } own && Regex.Match(own.Value, "^\\{Binding (\\w+)\\}$") is { Success: true } d) context = Follow(context, d.Groups[1].Value);
            foreach (var a in e.Attributes().Where(a => a.Value.StartsWith("{Binding ", StringComparison.Ordinal)))
            {
                var path = Regex.Match(a.Value, "^\\{Binding (?:Path=)?([\\w.]+)(?=[,}])").Groups[1].Value;
                if (path.Length == 0 || a.Value.Contains("ElementName=", StringComparison.Ordinal) || a.Value.Contains("x:Static", StringComparison.Ordinal)) continue;
                var from = a.Value.Contains("AncestorType=Window", StringComparison.Ordinal) ? typeof(MainViewModel) : a.Value.Contains("AncestorType=UserControl", StringComparison.Ordinal) ? viewModel
                    : a.Name.LocalName == "DataContext" ? null : context;
                if (a.Name.LocalName == "DataContext") continue;   // followed above
                followed++;
                if (Follow(from, path) is null) problems.Add($"{e.Name.LocalName}.{a.Name.LocalName}=\"{a.Value}\"");
            }
            // the rows of a list or of a table have the type of its items
            var items = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemsSource")?.Value is { } source && Regex.Match(source, "^\\{Binding ([\\w.]+)[,}]") is { Success: true } i ? Item(Follow(context, i.Groups[1].Value)) : null;
            foreach (var child in e.Elements())
                Walk(child, items is not null && child.Name.LocalName is "DataGrid.Columns" or "ItemsControl.ItemTemplate" ? items : child.Name.LocalName == "DataTemplate" && child.Attributes().Any(k => k.Value == "NameAndValue") ? typeof(SettingLine) : context);
        }
        Walk(XDocument.Parse(Xaml(file)).Root!, viewModel);
        Assert.True(followed >= atLeast, $"only {followed} bindings followed: the scan is broken");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // ───────────── the options that moved here ─────────────

    [Fact]
    public void Each_moved_option_is_in_one_place_and_a_button_leads_there_from_the_old_one()
    {
        var settings = Xaml("Views/SettingsView.xaml"); var accounts = Xaml("Views/AuthView.xaml"); var investigation = Xaml("Views/InvestigationView.xaml");
        foreach (var name in new[] { "{Binding IdleLockMinutes,", "{Binding LockoutThreshold,", "{Binding MissingCrlRefuse}", "{Binding SavePolicyCommand}", "Auth.ImportDataPackCommand}", "{Binding SigningKeyPath,", "{Binding SignerName,", "{Binding TrustedKeysText,", "{Binding SaveSigningCommand}" })
            Assert.Contains(name, settings);
        Assert.DoesNotMatch("SavePolicyCommand|ImportDataPackCommand|IdleLockMinutes|LockoutThreshold|MissingCrlRefuse", accounts);
        Assert.DoesNotMatch("SaveSigningSettingsCommand|SigningKeyPath|SignerName|TrustedKeysText", investigation);
        foreach (var old in new[] { accounts, investigation })
            Assert.Contains("Content=\"Deschide „Setări”\" Command=\"{Binding DataContext.OpenSettingsCommand, RelativeSource={RelativeSource AncestorType=Window}}\"", old);
    }

    private const string AdminAccount = @"STATIE\admin", AdminPassword = "Parola-Foarte-Lunga-2026!";
    private static AuthSession SignInAdministrator()
    {
        Assert.True(AuthApp.Service.CreatePrimaryAdmin(AdminAccount, "Administrator", AdminPassword).Ok);
        var session = AuthApp.Service.SignInWithPassword(AdminAccount, AdminPassword, notice: new AuthService.NoticeAcceptance("t", "implicit")).Session!;
        SetSession(session);
        return session;
    }
    private static string AuditText()
    {
        AuthApp.Service.VerifyAuditSnapshot(out var content);
        return System.Text.Encoding.UTF8.GetString(content);
    }

    [Fact]
    public void The_administrator_saves_the_parameters_and_the_change_is_in_the_audit()
    {
        SignInAdministrator();
        var page = Page(new Shell());
        page.Auth.ReloadPolicy();
        Assert.Equal(("10", "5"), (page.Auth.IdleLockMinutes, page.Auth.LockoutThreshold));
        page.Auth.IdleLockMinutes = " 15 "; page.Auth.LockoutThreshold = "4"; page.Auth.MissingCrlRefuse = true;
        page.Auth.SavePolicyCommand.Execute(null);
        Assert.StartsWith("Parametrii au fost salvați", page.Auth.PolicyStatus);
        var p = AuthApp.Service.Policy;
        Assert.Equal((15, 4, MissingCrlPolicy.Refuse), (p.IdleLockMinutes, p.LockoutThreshold, p.MissingCrl));
        Assert.Contains("auth.policy_changed", AuditText());
        Assert.Equal(["după 15 minute fără mouse și tastatură", "după 4 încercări", "dacă lipsește sau nu este la zi, autentificarea cu cardul se refuză"], page.SecurityLines.Select(l => l.Value));
    }

    [Theory]
    [InlineData("0", "5")]
    [InlineData("481", "5")]
    [InlineData("-10", "5")]
    [InlineData("zece", "5")]
    [InlineData("", "5")]
    [InlineData("10,5", "5")]
    [InlineData("10", "2")]
    [InlineData("10", "21")]
    [InlineData("10", "")]
    [InlineData("99999999999", "5")]
    public void A_value_out_of_the_limits_is_refused_and_nothing_is_saved(string minutes, string attempts)
    {
        SignInAdministrator();
        var page = Page(new Shell());
        page.Auth.IdleLockMinutes = minutes; page.Auth.LockoutThreshold = attempts; page.Auth.MissingCrlRefuse = true;
        page.Auth.SavePolicyCommand.Execute(null);
        Assert.StartsWith("Nu s-a salvat nimic", page.Auth.PolicyStatus);
        Assert.Contains(attempts == "5" ? "între 1 și 480" : "între 3 și 20", page.Auth.PolicyStatus);
        var p = AuthApp.Service.Policy;
        Assert.Equal((10, 5, MissingCrlPolicy.Warn), (p.IdleLockMinutes, p.LockoutThreshold, p.MissingCrl));
        Assert.DoesNotContain("auth.policy_changed", AuditText());
    }

    /// <summary>The page hides the controls from an operator; the service refuses the change also when the command is reached another way.</summary>
    [Fact]
    public void An_operator_cannot_change_the_parameters_nor_bring_lists_by_calling_the_commands()
    {
        var page = Page(new Shell());
        SetSession(SessionOf(AuthRole.Operator));
        page.Auth.IdleLockMinutes = "480"; page.Auth.LockoutThreshold = "20";
        page.Auth.SavePolicyCommand.Execute(null);
        Assert.StartsWith("Refuzat", page.Auth.PolicyStatus);
        Assert.Equal((10, 5), (AuthApp.Service.Policy.IdleLockMinutes, AuthApp.Service.Policy.LockoutThreshold));
        Assert.Equal("10", page.Auth.IdleLockMinutes);   // the page shows what applies, not what was typed
        page.Auth.ImportDataPackCommand.Execute(null);
        Assert.Contains("administratorul global", page.Auth.DataPackStatus);
        SetSession(null);
        page.Auth.SavePolicyCommand.Execute(null);
        Assert.StartsWith("Refuzat", page.Auth.PolicyStatus);
    }

    [Fact]
    public void The_signature_settings_are_saved_after_the_audit_and_the_answer_stays_on_this_page()
    {
        var file = Path.Combine(_dir, "report_signing.json");
        InvestigationViewModel.SigningSettingsPathOverride = file;
        try
        {
            var page = Page(new Shell());
            page.Investigation.ReportStatus = "rezultatul paginii de investigație";
            page.Investigation.SigningKeyPath = Path.Combine(_dir, "Ionescu", "cheie.pem"); page.Investigation.TrustedKeysText = "AAAA\nBBBB";
            page.SaveSigningCommand.Execute(null);
            Assert.Contains("2 chei de încredere", page.SigningStatus);
            Assert.Contains("fără cheie de semnare accesibilă", page.SigningStatus);
            Assert.Equal("rezultatul paginii de investigație", page.Investigation.ReportStatus);
            Assert.True(File.Exists(file));
            Assert.Contains("report.signing_settings", AuditText());
            Assert.DoesNotContain("Ionescu", AuditText());

            File.Delete(file);
            File.Delete(AuthApp.Service.AuditPath);
            Directory.CreateDirectory(AuthApp.Service.AuditPath);   // the journal cannot be written any more
            page.SaveSigningCommand.Execute(null);
            Assert.StartsWith("Nu s-a salvat nimic", page.SigningStatus);
            Assert.False(File.Exists(file));
        }
        finally { InvestigationViewModel.SigningSettingsPathOverride = null; }
    }

    [Fact]
    public void A_version_without_a_key_for_data_packs_says_so_and_offers_no_button_that_only_refuses()
    {
        var keys = DataPack.TrustedKeys;
        try
        {
            var page = Page(new Shell());
            DataPack.TrustedKeys = [];
            Assert.True(page.RefusesDataPacks);
            Assert.False(page.AcceptsDataPacks);
            DataPack.TrustedKeys = ["cheie"];
            Assert.True(page.AcceptsDataPacks);
        }
        finally { DataPack.TrustedKeys = keys; }
    }

    // ───────────── Afișare ─────────────

    [Fact]
    public void The_size_of_the_text_is_applied_and_kept()
    {
        var page = Page(new Shell());
        Assert.Equal(3, page.TextScaleNames.Count);
        Assert.Equal(0, page.TextScaleIndex);
        page.TextScaleIndex = 1;
        Assert.Equal(1, page.TextScaleIndex);
        Assert.Equal(115, new UiSettingsStore(StorePath).Current.TextScale);
        page.TextScaleIndex = -1;   // what a list sends while its items are replaced
        page.TextScaleIndex = 7;
        Assert.Equal(115, new UiSettingsStore(StorePath).Current.TextScale);
    }

    [Fact]
    public void Only_pages_that_can_open_here_are_offered_as_start_page()
    {
        var page = Page(new Shell(tab => tab != RoleProfiles.TabStationControl));
        Assert.Equal(["Acasă", "Investigație completă (caz)", "Ultima pagină folosită"], page.StartPageChoices.Select(c => c.Title));
        page.SelectedStartPage = page.StartPageChoices[1];
        Assert.Equal(StartPage.Investigation, new UiSettingsStore(StorePath).Current.StartPage);
        Assert.Equal("Investigație completă (caz)", page.SelectedStartPage?.Title);
        Assert.Equal("", page.StartPageNote);
    }

    [Fact]
    public void A_start_page_that_is_no_longer_there_is_shown_as_Acasă_and_said()
    {
        new UiSettingsStore(StorePath).Update(s => s with { StartPage = StartPage.StationControl });
        var page = Page(new Shell(_ => false));
        Assert.Equal("Acasă", page.SelectedStartPage?.Title);
        Assert.Contains("„Control stație”", page.StartPageNote);
        Assert.Contains("„Acasă”", page.StartPageNote);
    }

    [Fact]
    public void A_damaged_choices_file_is_said_and_replaced_only_by_the_button()
    {
        File.WriteAllText(StorePath, "{ nu e json");
        var page = Page(new Shell());
        Assert.True(page.CanReplaceDisplayFile);
        Assert.Contains(StorePath, page.DisplayFileNote);
        page.TextScaleIndex = 2;                                   // applied now ...
        Assert.Equal(2, page.TextScaleIndex);
        Assert.Equal("{ nu e json", File.ReadAllText(StorePath));   // ... and nothing written over the file
        page.ReplaceDisplayFileCommand.Execute(null);
        Assert.Equal(130, new UiSettingsStore(StorePath).Current.TextScale);
        Assert.Equal("", page.DisplayFileNote);
        Assert.Contains(Directory.GetFiles(_dir), f => Path.GetFileName(f).Contains(".deteriorat-"));
        Assert.Contains("deteriorat a fost păstrat", page.DisplayStatus);
    }

    // ───────────── Rapoarte ─────────────

    [Fact]
    public void The_header_preview_shows_what_is_printed_and_says_what_is_empty()
    {
        var lines = SettingsViewModel.HeaderPreview(new ReportHeaderProfile { Unit = " Unitatea de probă ", InspectorFunction = "ofițer de securitate", ExtraFields = [new() { Label = "Dosar", Value = "12" }, new() { Label = "", Value = "x" }] });
        Assert.Equal(["Unitatea", "Structura", "Funcția celui care controlează", "Dosar", "Semnătura din stânga", "Semnătura din dreapta"], lines.Select(l => l.Label));
        Assert.Equal("Unitatea de probă", lines[0].Value);
        Assert.StartsWith("necompletat", lines[1].Value);
        Assert.Equal("12", lines[3].Value);
    }

    [Fact]
    public void The_masked_export_line_follows_the_choice_of_the_investigation_page()
    {
        var all = SettingsViewModel.MaskedText(RedactionPolicy.Default);
        foreach (var c in RedactionPolicy.All) Assert.Contains(RedactionPolicy.Name(c), all);
        Assert.Contains("nu se poate inversa", all);
        Assert.DoesNotContain("e-mailuri", SettingsViewModel.MaskedText(new(RedactionMode.Reversible, [PiiCategory.Users])));
        Assert.Contains("ar arăta totul", SettingsViewModel.MaskedText(new(RedactionMode.Irreversible, [])));
    }

    // ───────────── Securitate: rights ─────────────

    [Fact]
    public void An_operator_reads_the_security_options_with_the_reason_and_an_administrator_may_change_them()
    {
        var page = Page(new Shell());
        using (SignedIn(AuthRole.Operator))
        {
            Assert.False(page.MayChangeSecurity);
            Assert.Contains("administrator", page.SecurityNote);
            Assert.False(page.ShowAudit);
        }
        using (SignedIn(AuthRole.Administrator))
        {
            Assert.True(page.MayChangeSecurity, page.SecurityNote);
            Assert.True(page.ShowAudit);
        }
    }

    [Fact]
    public async Task The_audit_is_read_only_for_the_administrator()
    {
        int reads = 0;
        var sources = new SettingsSources { Audit = () => { reads++; return new("în ordine", true, [new("azi", "cod")]); }, BaseDirectory = _dir, DataDirectory = _dir, CommonDirectory = _dir, About = () => null };
        var page = Page(new Shell(), sources);
        using (SignedIn(AuthRole.Operator)) await page.RefreshAsync();
        Assert.Equal(0, reads);
        Assert.Empty(page.AuditSignatures);
        using (SignedIn(AuthRole.Administrator)) await page.RefreshAsync();
        Assert.Equal(1, reads);
        Assert.Single(page.AuditSignatures);
        using (SignedIn(AuthRole.Operator)) await page.RefreshAsync();
        Assert.Empty(page.AuditSignatures);   // nothing of the administrator's view stays for the next person
        Assert.Equal("", page.AuditState);
    }

    [Fact]
    public void The_last_codes_and_signatures_come_from_the_journal_newest_first()
    {
        AuthApp.Record(OperationAudit.AnchorRecorded, "seq=3; anchor=ABCD-1; chain=x; reason=control");
        AuthApp.Record("test.other", "seq=9; anchor=ZZZZ");
        AuthApp.Record(OperationAudit.ReportOfficerSigned, "report=raport.pdf; original_sha256=1; signed_sha256=2; cert_fingerprint=3; signer=Ofițer de probă; verdict=VALID");
        var read = SettingsAudit.Read();
        Assert.True(read.Readable, read.State);
        Assert.Equal(2, read.Signatures.Count);
        Assert.Contains("raport.pdf", read.Signatures[0].Value);
        Assert.Contains("Ofițer de probă", read.Signatures[0].Value);
        Assert.Contains("ABCD-1", read.Signatures[1].Value);
    }

    [Fact]
    public void A_journal_that_does_not_verify_shows_none_of_its_entries()
    {
        AuthApp.Record(OperationAudit.AnchorRecorded, "seq=3; anchor=ABCD-1; chain=x; reason=control");
        AuthApp.Service.VerifyAuditSnapshot(out var content);
        var broken = new ChainVerification("audit", ChainStatus.Broken, 1, 0, 1, "hash", "lanț întrerupt");
        var read = SettingsAudit.Read(broken, content);
        Assert.False(read.Readable);
        Assert.Empty(read.Signatures);
        Assert.Contains("nu se verifică", read.State);
    }

    // ───────────── Date ─────────────

    [Fact]
    public void The_data_card_counts_the_cases_and_says_the_free_space()
    {
        var data = Path.Combine(_dir, "date");
        foreach (var name in new[] { "A", "B" })
        {
            Directory.CreateDirectory(Path.Combine(data, "Cases", name, "Raw"));
            File.WriteAllText(Path.Combine(data, "Cases", name, "case.json"), "{}");
            File.WriteAllBytes(Path.Combine(data, "Cases", name, "Raw", "x.bin"), new byte[512 * 1024]);
        }
        Directory.CreateDirectory(Path.Combine(data, "Cases", "nu-e-caz"));
        var lines = StationData.Read(data, "comune", _ => (3L << 30, 10L << 30)).ToDictionary(l => l.Label, l => l.Value);
        Assert.Equal(data, lines["Folderul cazurilor și al bazei de lucru"]);
        Assert.Equal("3 GB din 10 GB", lines["Spațiu liber pe acel disc"]);
        Assert.StartsWith("2 cazuri, 1 MB", lines["Cazuri în acest folder"]);
        Assert.Contains("comune", lines["Datele comune ale stației"]);
        var empty = StationData.Read(Path.Combine(_dir, "nimic"), "comune", _ => null).ToDictionary(l => l.Label, l => l.Value);
        Assert.Equal("niciun caz", empty["Cazuri în acest folder"]);
        Assert.Equal("nu a putut fi aflat", empty["Spațiu liber pe acel disc"]);
    }

    [Fact]
    public async Task The_buttons_of_the_data_card_answer_on_the_page()
    {
        var shell = new Shell { Emptied = "Baza de lucru a fost golită." };
        var page = Page(shell);
        page.OpenDataFolderCommand.Execute(null);
        Assert.Contains("nu există încă", page.DataStatus);
        await page.EmptyWorkingDatabaseCommand.ExecuteAsync(null);
        Assert.Equal("Baza de lucru a fost golită.", page.DataStatus);
        page.OpenPageCommand.Execute("21");
        Assert.Equal([21], shell.Opened);
    }

    // ───────────── the files of the program ─────────────

    private string Package(params (string Name, string Content)[] files)
    {
        var dir = Path.Combine(_dir, "program");
        var lines = new List<string>();
        foreach (var (name, content) in files)
        {
            var path = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            lines.Add($"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))} *{name}");
        }
        File.WriteAllText(Path.Combine(dir, InstalledFiles.ListName), string.Join("\n", lines) + "\n");
        return dir;
    }
    private static readonly NativeManifestCheck Libraries = new(true, []);

    [Fact]
    public void Files_that_are_those_of_the_package_are_said_unchanged_and_the_licence_beside_them_is_not_a_change()
    {
        var dir = Package(("LogAnalyzer.exe", "MZ"), ("docs/ghid.html", "x"));
        File.WriteAllText(Path.Combine(dir, "license.lic"), "x");
        var check = InstalledFiles.Check(dir, Libraries);
        Assert.True(check.Same, check.Sentence);
        Assert.Contains("2 fișiere", check.Sentence);
        Assert.Empty(check.Details);
        Assert.Contains("semnătura programului", check.Sentence);   // a list beside the program is not a proof of who made it
    }

    [Fact]
    public void A_changed_a_missing_and_an_added_program_file_are_named()
    {
        var dir = Package(("LogAnalyzer.exe", "MZ"), ("a.dll", "1"), ("b.dll", "2"));
        File.WriteAllText(Path.Combine(dir, "a.dll"), "altceva");
        File.Delete(Path.Combine(dir, "b.dll"));
        File.WriteAllText(Path.Combine(dir, "version.dll"), "x");
        var check = InstalledFiles.Check(dir, Libraries);
        Assert.False(check.Same);
        Assert.Equal(["schimbat: a.dll", "lipsește: b.dll", "nu era în pachet: version.dll"], check.Details);
        Assert.False(InstalledFiles.Check(Package(("LogAnalyzer.exe", "MZ")), new NativeManifestCheck(false, ["x.dll lipsește"])).Same);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nu este o listă\n")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000 *../afara.dll\n")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000 */etc/passwd\n")]
    public void Without_a_usable_list_nothing_is_called_unchanged(string? list)
    {
        var dir = Path.Combine(_dir, "program");
        Directory.CreateDirectory(dir);
        if (list is not null) File.WriteAllText(Path.Combine(dir, InstalledFiles.ListName), list);
        var check = InstalledFiles.Check(dir, Libraries);
        Assert.False(check.Same);
        Assert.Contains("nu se pot compara", check.Sentence);
        Assert.DoesNotContain("neschimbate", check.Sentence);
    }

    [Fact]
    public void The_date_of_the_version_is_shown_only_when_the_package_says_it()
    {
        Assert.Null(ReleaseFacts.VersionDate(_dir));
        File.WriteAllText(Path.Combine(_dir, "Retea.cdx.json"), "{\"metadata\":{\"timestamp\":\"2026-12-20T10:00:00Z\"}}");
        Assert.Equal("2026-12-20", ReleaseFacts.VersionDate(_dir));
        File.WriteAllText(Path.Combine(_dir, "Retea.cdx.json"), "{\"metadata\":{\"timestamp\":\"ieri\"}}");
        Assert.Null(ReleaseFacts.VersionDate(_dir));
        File.WriteAllText(Path.Combine(_dir, "Retea.cdx.json"), "nu e json");
        Assert.Null(ReleaseFacts.VersionDate(_dir));
    }

    [Fact]
    public void The_rules_line_never_hides_a_catalogue_that_could_not_be_read()
    {
        Assert.Contains("nu au putut fi citite", SettingsViewModel.RulesText(null, 14));
        var read = SettingsViewModel.RulesText(new RuleCatalog(1234, 0, 1, []), 14);
        Assert.Contains("1.234", read);
        Assert.Contains("1 fișier de reguli nu a putut fi citit", read);
        Assert.Contains("14", read);
    }
}
