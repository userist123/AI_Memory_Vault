using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>T11-25, T11-26, T11-28, T11-29, T12-15: no empty table without a sentence, no cell that cuts its text in the middle of a letter, the refusal of a page above its tables.</summary>
public sealed class X11PagesTests
{
    private const string Live = "Views/LiveSocView.xaml", Isolation = "Edition/Unclassified/ProcessContainmentView.xaml", DomainPage = "Edition/Unclassified/DomainInvestigationView.xaml",
        Custody = "Views/ChainOfCustodyView.xaml", Events = "Views/EventExplorerView.xaml", Policy = "Views/PolicyView.xaml", AccountsPage = "Views/AuthView.xaml", Alerts = "Views/AlertsAndRulesView.xaml";

    private static IEnumerable<XElement> Named(string page, string name) => Xaml(page).Descendants().Where(e => e.Name.LocalName == name);

    /// <summary>The style of an element: the key it names, or the key its local style is based on.</summary>
    private static string StyleOf(XElement e) => Attr(e, "Style") + string.Concat(e.Elements().Where(x => x.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))
        .Elements().Select(s => Attr(s, "BasedOn")));

    [Theory]
    [InlineData(Live, 2)]
    [InlineData(Isolation, 2)]
    [InlineData(DomainPage, 4)]
    [InlineData(Custody, 2)]
    [InlineData(Events, 2)]
    [InlineData(Policy, 7)]
    [InlineData(AccountsPage, 5)]
    [InlineData(Alerts, 1)]
    public void Every_table_that_can_be_empty_says_why_and_what_to_do(string page, int tables)
    {
        var grids = Named(page, "DataGrid").Concat(Named(page, "ListBox")).ToList();
        Assert.Equal(tables, grids.Count);
        foreach (var rows in grids.Select(g => Attr(g, "ItemsSource")))
        {
            if (rows == "{Binding Accounts}") continue;   // shown to an administrator only, whose own account is in it
            var hint = Named(page, "TextBlock").SingleOrDefault(t => Attr(t, "Tag") == rows.Replace("}", ".Count}"));
            Assert.True(hint is not null, $"{page}: {rows} is empty without a word");
            Assert.Contains("EmptyTableHintStyle", StyleOf(hint!));
            var words = Attr(hint!, "Text") + string.Concat(hint!.Descendants().Where(s => Attr(s, "Property") == "Text").Select(s => Attr(s, "Value")));
            Assert.True(words.StartsWith("{Binding ", StringComparison.Ordinal) || words.Contains('.'), $"{page}: {rows}: „{words}”");
        }
    }

    [Theory]
    [InlineData(Live)]
    [InlineData(Isolation)]
    [InlineData(DomainPage)]
    [InlineData(Custody)]
    [InlineData(Events)]
    [InlineData(Policy)]
    [InlineData(AccountsPage)]
    [InlineData(Alerts)]
    public void No_cell_cuts_a_letter_in_half(string page) => Assert.Empty(Named(page, "DataGridTextColumn").Where(c =>
        !(Attr(c, "ElementStyle").Length > 0 || c.Descendants().Any(s => Attr(s, "Property") is "TextWrapping" or "TextTrimming" || Attr(s, "BasedOn").Contains("CellTextStyle")))).Select(c => page + ": " + Attr(c, "Header")));

    [Theory]
    [InlineData(Isolation)]
    [InlineData(DomainPage)]
    public void The_answer_of_the_last_button_stands_above_the_tables(string page)
    {
        var all = Xaml(page).Descendants().ToList();
        var answer = all.Single(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding Status}");
        Assert.True(all.IndexOf(answer) < all.FindIndex(e => e.Name.LocalName == "DataGrid"), page);
        Assert.Equal("14", Attr(answer, "FontSize"));
        Assert.True(Attr(answer, "TextWrapping") == "Wrap" || Attr(answer, "Style").Contains("EmptyHintStyle"), page);   // that style wraps and hides an empty line
        Assert.Equal("Polite", Attr(answer, "AutomationProperties.LiveSetting"));
        // it stands in its own row of the page, not in the row of the tables
        string Row(XElement e) => Attr(e.AncestorsAndSelf().First(a => Attr(a, "Grid.Row").Length > 0 && a.Parent!.Parent!.Name.LocalName == "UserControl"), "Grid.Row");
        Assert.NotEqual(Row(all.First(e => e.Name.LocalName == "DataGrid")), Row(answer));
    }

    [Fact]
    public void An_empty_isolation_table_tells_not_searched_from_nothing_found()
    {
        Assert.StartsWith("Nu s-a căutat încă.", ContainmentViewModel.NotSearchedHint);
        var after = ContainmentViewModel.NothingFoundHint(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        Assert.Contains("23.12.2026", after);
        Assert.Contains("nu a găsit niciun program de verificat", after);
        Assert.Contains("S-au văzut numai programele pornite în acel moment", after);   // a clean search proves nothing about the hours before it
    }

    [Fact]
    public void The_domain_page_names_the_field_instead_of_a_place_on_the_screen()
    {
        // the answer stands above the tabs now: „mai sus” would point at nothing
        var line = DomainInvestigationViewModel.NoDomainLine(false, "")!;
        Assert.DoesNotContain("mai sus", line);
        Assert.Contains("câmpul „Controler de domeniu”", line);
        Assert.Contains(Named(DomainPage, "TextBox"), t => Attr(t, "AutomationProperties.Name") == "Controler de domeniu");
        Assert.Contains("Investighează utilizatorul", DomainInvestigationViewModel.NoUserYetHint);
    }

    /// <summary>T11-25: „Detalii” showed a few letters and a row was five lines high, because the nine columns asked for more than the page has.</summary>
    [Fact]
    public void The_custody_table_fits_the_page_and_the_opened_row_says_the_whole_line()
    {
        var table = Named(Custody, "DataGrid").First();
        double Min(string header) => double.Parse(Attr(table.Descendants().Single(c => Attr(c, "Header") == header), "MinWidth"), CultureInfo.InvariantCulture);
        var all = table.Descendants().Where(c => c.Name.LocalName == "DataGridTextColumn").Sum(c => double.Parse(Attr(c, "MinWidth"), CultureInfo.InvariantCulture));
        Assert.True(all <= 980, $"the columns ask for at least {all} px");   // a page is about 1030 px wide in a 1366 px window
        Assert.True(Min("Detalii") >= 120);
        foreach (var style in Named(Custody, "Style").Where(st => Attr(st, "Key").StartsWith("CustodyCell", StringComparison.Ordinal)))
            Assert.Equal("{StaticResource TwoLineCellTextStyle}", Attr(style, "BasedOn"));
        var opened = table.Descendants().Single(e => e.Name.LocalName == "DataGrid.RowDetailsTemplate").Descendants().Select(e => Attr(e, "Text")).Where(t => t.Length > 0).ToList();
        Assert.Contains(opened, t => t.Contains("Binding Details") && t.Contains("CustodyWords"));
        Assert.Contains(opened, t => t.Contains("Binding Sha256"));
    }

    /// <summary>T11-29: an action code written in the custody chain is never shown as the program writes it. A new code without words fails here.</summary>
    [Fact]
    public void Every_action_of_the_custody_chain_is_said_in_words()
    {
        var codes = CustodyActions();
        Assert.Superset(new HashSet<string> { "acquired", "imported", "authorized", "derived", "remote-collected", "parsed", "output.written", "output.withdrawn",
            "state.transition", "state.disposed", "warning.collector_admin", "archive.imported_unverified" }, codes);
        foreach (var code in codes)
        {
            var said = CustodyWords.Action(CustodyOverview.ActionText(code));
            Assert.True(said != code && !said.Contains('.') && !said.Contains('_'), $"„{code}” is shown as „{said}”");
        }
        // the column really asks for the words, and so does the ledger of the session
        foreach (var column in new[] { "ActionText", "ActionType" })
            Assert.Contains("Binding=\"{Binding " + column + ", Converter={x:Static conv:CustodyWords.Instance}, ConverterParameter=action}\"", Source(Custody));
        foreach (Match m in Regex.Matches(Source("ViewModels/MainViewModel.cs"), "_provenanceLedger\\.AppendEntry\\(\"([A-Z_]+)\""))
            Assert.NotEqual(m.Groups[1].Value, CustodyWords.Action(m.Groups[1].Value));
    }

    /// <summary>The instrument of a line: every part of the program that records an output or registers a file has a name in words.</summary>
    [Fact]
    public void Every_instrument_of_the_custody_chain_is_said_in_words()
    {
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, code) in Sources())
        {
            foreach (Match m in Regex.Matches(code, "\\b(?:RecordOutput|RecordTransformation|WithdrawOutput)\\("))
                foreach (var argument in Arguments(code, m.Index + m.Length - 1).Skip(1).Take(1))
                    parts.UnionWith(TextOf(code, argument) is { } constant ? [constant] : Regex.Matches(argument, "\"([A-Z][A-Za-z.]+)\"").Select(x => x.Groups[1].Value));
            foreach (Match m in Regex.Matches(code, "const string (?:Collector|CollectorName) = \"([^\"]+)\"")) parts.Add(m.Groups[1].Value);
        }
        Assert.Superset(new HashSet<string> { "InvestigationPipeline", "DetectionEngine", "VaultExport", "EvidenceGraph", "LocalModel", "LogAnalyzer.Verification", "RegfLogReplay" }, parts);
        foreach (var part in parts) Assert.True(CustodyWords.Tool(part + " 1.0") != part + " 1.0", $"„{part}” is shown as it is written");
        Assert.Equal("jurnalele Windows 2.1", CustodyWords.Tool("EventLogCollector 2.1"));
        Assert.Equal("Import note.txt", CustodyWords.Of("Import note.txt"));   // a path is never read as an instrument
    }

    [Theory]
    [InlineData("Analysis/schema_manifest.json", "lista versiunilor de format")]
    [InlineData("ACQUIRED->VERIFIED", "din „colectată” în „verificată”")]
    [InlineData("ARCHIVED->DISPOSED approvers=user;admin reason=termen expirat · stația LAB-PC", "din „arhivată” în „scoasă din uz”; au aprobat user și admin; motivul: termen expirat · stația LAB-PC")]
    [InlineData("Exports/vault_refused.json", "rezultatele care nu pot intra în baza de cunoștințe, cu motivul")]
    [InlineData("Evidence/note UNVERIFIED.txt", "Evidence/note UNVERIFIED.txt")]
    public void A_file_or_a_change_of_state_is_said_in_words(string written, string said) => Assert.Equal(said, CustodyWords.Of(written));

    /// <summary>T12-15: at 1366 px with 125 % the plan had about half of the width its columns ask for, because the explanation beside it kept 420 px.</summary>
    [Theory]
    [InlineData(1280, false)]
    [InlineData(1126, false)]   // a window of 1366 px (the sidebar takes 240)
    [InlineData(853, true)]     // the same window at 125 %
    [InlineData(740, true)]     // the least width of a page
    public void The_plan_of_a_policy_has_the_width_its_columns_ask_for(double page, bool explanationUnder)
    {
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        static string Set(XElement of, string property) => Attr(of.Elements().Single(x => x.Name.LocalName == "Setter" && Attr(x, "Property") == property), "Value");
        var plan = Named(Policy, "DataGrid").Single(g => Attr(g, "ItemsSource") == "{Binding PlanRows}");
        var columns = plan.Descendants().Where(c => c.Name.LocalName is "DataGridTextColumn" or "DataGridTemplateColumn").Sum(c => Number(Attr(c, "MinWidth")));
        var explanation = plan.Ancestors().First(a => a.Name.LocalName == "DockPanel").Elements().Single(e => e.Name.LocalName == "Border").Descendants().First(e => e.Name.LocalName == "Style");
        var narrow = explanation.Descendants().Single(e => e.Name.LocalName == "DataTrigger");
        Assert.Equal(explanationUnder, LogAnalyzer.UI.Views.Controls.WidthThresholdConverter.IsVisible(page, Regex.Match(Attr(narrow, "Binding"), "ConverterParameter=([^}]+)}").Groups[1].Value));
        Assert.Equal("Right", Set(explanation, "DockPanel.Dock"));
        Assert.Equal("Bottom", Set(narrow, "DockPanel.Dock"));
        double room = page - 48 - 2 - 16 - 16 - (explanationUnder ? 0 : Number(Set(explanation, "Width")) + 8);   // the margins of the page, of the tab and of the table
        Assert.True(room >= columns, $"{page}: {room} px for columns that ask for {columns}");
        // under the plan the explanation needs its own height: the tabs ask for it at the same width, the page scrolls, and the plan keeps several rows
        var tabs = Named(Policy, "TabControl").Single().Elements().Single(e => e.Name.LocalName == "TabControl.Style").Elements().Single();
        var taller = tabs.Descendants().Single(e => e.Name.LocalName == "DataTrigger");
        Assert.Equal(Attr(narrow, "Binding"), Attr(taller, "Binding"));
        Assert.Equal("{StaticResource {x:Type TabControl}}", Attr(tabs, "BasedOn"));
        Assert.Equal(360, Number(Set(tabs, "ctrl:PageFill.MinHeight")));
        Assert.True(Number(Set(taller, "ctrl:PageFill.MinHeight")) - Number(Set(narrow, "MaxHeight")) >= 340);
    }

    /// <summary>T12-15: at 1366x768 and 125 % (566 units of height) a page grows and scrolls, instead of leaving a table or the source of a rule without height.</summary>
    [Fact]
    public void A_low_window_scrolls_the_page_instead_of_squeezing_its_parts()
    {
        const string least = "PageFill.MinHeight";
        var source = Named(Alerts, "TextBox").Single(t => Attr(t, "AutomationProperties.Name") == "Sursa regulii");
        Assert.Equal("560", Attr(source.Ancestors().Single(a => Attr(a, least).Length > 0), least));
        Assert.Equal("300", Attr(Named(Live, "DataGrid").First().Ancestors().Single(a => Attr(a, least).Length > 0), least));
        var tabs = Named(DomainPage, "TabControl").Single();
        Assert.Equal("E-mail", Attr(tabs.Elements().Where(e => e.Name.LocalName == "TabItem").ElementAt(2), "Header"));
        var style = tabs.Descendants().First(e => e.Name.LocalName == "Style");
        Assert.Equal("{StaticResource {x:Type TabControl}}", Attr(style, "BasedOn"));
        Assert.Equal(["ctrl:PageFill.MinHeight=460", "ctrl:PageFill.MinHeight=620"], style.Descendants().Where(e => e.Name.LocalName == "Setter").Select(e => Attr(e, "Property") + "=" + Attr(e, "Value")));
        var mail = style.Descendants().Single(e => e.Name.LocalName == "Trigger");
        Assert.Equal("SelectedIndex=2", Attr(mail, "Property") + "=" + Attr(mail, "Value"));
    }

    [Fact]
    public void The_name_of_a_rule_has_its_own_row_and_the_way_of_signing_in_fits_in_two_lines()
    {
        var name = Named(Alerts, "TextBox").Single(t => Attr(t, "AutomationProperties.Name") == "Numele regulii").Parent!;
        Assert.DoesNotContain(name.Elements(), e => e.Name.LocalName == "ComboBox");
        Assert.Contains(name.Elements(), e => Attr(e, "Text") == "Numele regulii:");
        Assert.Contains(Named(Alerts, "ComboBox").Single(t => Attr(t, "AutomationProperties.Name") == "Tipul regulii").Parent!.Elements(), e => Attr(e, "Text") == "Tipul regulii:");
        const string longest = "card sau cont + parolă (principal)";
        Assert.Contains("\"" + longest + "\"", Source("ViewModels/AuthViewModel.cs"));
        var width = double.Parse(Attr(Named(AccountsPage, "DataGridTextColumn").Single(c => Attr(c, "Header") == "Autentificare"), "MinWidth"), CultureInfo.InvariantCulture);
        Assert.True(width >= longest.Length * 7.5 / 2 + 24, $"{width} px");
    }

    /// <summary>T11-28: one name for one thing. The filter of the column „Nivel” has its name and its words; the correlated alerts have the name the home page counts them under.</summary>
    [Fact]
    public void The_level_filter_and_the_list_of_alerts_have_one_name()
    {
        var words = Named(Events, "CheckBox").ToDictionary(c => Attr(c, "IsChecked"), c => Attr(c, "Content"));
        foreach (var (filter, level) in new[] { ("FilterCritical", "Critical"), ("FilterHigh", "Error"), ("FilterMedium", "Warning"), ("FilterInfo", "Information") })
            Assert.Equal(LogAnalyzer.Core.Services.EventLevelText.Romanian(level), words["{Binding " + filter + "}"]);
        Assert.Contains(Named(Events, "TextBlock"), t => Attr(t, "Text") == "Nivel:");
        Assert.DoesNotContain(Xaml(Events).Descendants().Attributes(), a => a.Value.Contains("everit", StringComparison.Ordinal));
        Assert.Contains(Named(Alerts, "TextBlock"), t => Attr(t, "Text") == "Alerte corelate");
        Assert.DoesNotContain("Alerte de incident active", Source(Alerts));
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(AppDir(), relative));

    private static IEnumerable<(string File, string Code)> Sources() => Directory.GetDirectories(Path.GetDirectoryName(AppDir())!, "LogAnalyzer.*")
        .Where(d => !d.EndsWith("Tests", StringComparison.Ordinal)).SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
        .Where(f => !f.Replace('\\', '/').Contains("/obj/") && !f.Replace('\\', '/').Contains("/bin/")).Select(f => (f, File.ReadAllText(f)));

    /// <summary>Every action code given to <c>new CustodyEntry(…)</c> of a case or to <c>RegisterStored(…)</c>, read from the sources (constants and the default value too).</summary>
    private static HashSet<string> CustodyActions()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, code) in Sources().Where(s => !s.File.EndsWith("ChainOfCustodyService.cs", StringComparison.Ordinal)))   // that one is another ledger, not the chain of a case
        {
            void Add(string argument)
            {
                if (Regex.Match(argument, "^\"([^\"]+)\"$") is { Success: true } text) codes.Add(text.Groups[1].Value);
                else if (TextOf(code, argument) is { } value) codes.Add(value);   // a constant, or the default value of the parameter
                else Assert.Fail($"{Path.GetFileName(file)}: the action „{argument}” cannot be read; add its words and teach this test");
            }
            foreach (Match m in Regex.Matches(code, "new CustodyEntry\\(")) Add(Arguments(code, m.Index + m.Length - 1)[2]);
            foreach (Match m in Regex.Matches(code, "\\.RegisterStored\\(|return RegisterStored\\("))
            {
                var a = Arguments(code, m.Index + m.Length - 1);
                if (a.FirstOrDefault(x => x.StartsWith("action:", StringComparison.Ordinal)) is { } named) Add(named[7..].Trim());
                else if (a.Count > 7 && !Regex.IsMatch(a[7], "^[a-zA-Z]+:")) Add(a[7]);
            }
        }
        return codes;
    }

    /// <summary>The text a constant (or a parameter by default) of this file has; null when the file gives it none.</summary>
    private static string? TextOf(string code, string name) => Regex.Match(code, $"\\b{Regex.Escape(name)} = \"([^\"]+)\"") is { Success: true } text ? text.Groups[1].Value : null;

    /// <summary>The arguments of the call whose bracket opens at <paramref name="open"/>, cut at its own commas (strings, their inserted parts and comments are stepped over).</summary>
    private static List<string> Arguments(string code, int open)
    {
        var found = new List<string>();
        int depth = 0, start = open + 1;
        for (int i = open + 1; i < code.Length; i++)
        {
            char c = code[i];
            if (c == '"') i = EndOfText(code, i);
            else if (c == '\'') i += code[i + 1] == '\\' ? 3 : 2;
            else if (c == '/' && code[i + 1] == '/') i = code.IndexOf('\n', i);
            else if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') { if (depth-- == 0) { found.Add(code[start..i].Trim()); return found; } }
            else if (c == ',' && depth == 0) { found.Add(code[start..i].Trim()); start = i + 1; }
        }
        return found;
    }

    private static int EndOfText(string code, int quote)
    {
        bool verbatim = false, inserts = false;
        for (int p = quote - 1; code[p] is '@' or '$'; p--) { verbatim |= code[p] == '@'; inserts |= code[p] == '$'; }
        for (int i = quote + 1; i < code.Length; i++)
        {
            if (code[i] == '\\' && !verbatim) i++;
            else if (code[i] == '"') { if (verbatim && code[i + 1] == '"') i++; else return i; }
            else if (code[i] == '{' && inserts)
            {
                if (code[i + 1] == '{') { i++; continue; }
                for (int depth = 1; depth > 0;) { i++; if (code[i] == '"') i = EndOfText(code, i); else if (code[i] == '{') depth++; else if (code[i] == '}') depth--; }
            }
        }
        return code.Length - 1;
    }
}
