using System.IO;
using System.Xml.Linq;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Page „Colectare date” had ten check boxes bound to nothing, showed another target than the one collected and had no folder button; the isolated edition
/// showed the whole form and a collector that only answers "unavailable".
/// </summary>
public sealed class CollectionPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-collect-" + Guid.NewGuid().ToString("N"));

    public CollectionPageTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private static XDocument Page() => XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "DataCollectionView.xaml"));

    [Fact]
    public void The_page_has_no_check_box_and_shows_the_real_target_folder_and_result()
    {
        var page = Page();
        Assert.DoesNotContain(page.Descendants(), e => e.Name.LocalName == "CheckBox");
        var xaml = page.ToString();
        Assert.DoesNotContain("LiveRemoteTargetHost", xaml);
        foreach (var binding in new[]
                 {
                     "{Binding CollectionTargetLine}", "{Binding CollectionOutputDir}", "{Binding SelectCollectionOutputDirCommand}", "{Binding SelectedTargetType}",
                     "{Binding CollectionScopeText}", "{Binding CollectionResultText, Mode=OneWay}", "{Binding CollectionUnavailableText}",
                 })
            Assert.Contains(binding, xaml);
    }

    [Fact]
    public void For_PC_and_Server_the_target_is_this_computer_whatever_was_typed()
    {
        foreach (var type in new[] { "PC", "Server" })
        {
            Assert.Equal("LAB-PC", CollectionPlan.HostnameFor(type, "ALT-NUME", "LAB-PC"));
            Assert.Equal("Acest calculator: LAB-PC", CollectionPlan.TargetLine(type, "ALT-NUME", "LAB-PC"));
        }
        Assert.Equal("NAS-1", CollectionPlan.HostnameFor("NAS", "NAS-1", "LAB-PC"));
    }

    [Fact]
    public void The_scope_text_differs_per_type_and_names_what_is_not_collected()
    {
        Assert.Contains("Nu se colectează: jurnalele Sysmon", CollectionPlan.Scope("PC"));
        Assert.DoesNotContain("cheile Run", CollectionPlan.Scope("Server"));
        Assert.Contains("nu se face", CollectionPlan.Scope("NAS"));
        Assert.Contains("Investigație completă (caz)", CollectionPlan.Unavailable);
    }

    [Fact]
    public void A_folder_that_is_relative_remote_in_a_system_folder_or_behind_a_link_is_refused()
    {
        var system = new[] { Path.Combine(_dir, "Windows") };
        Assert.NotNull(CollectionPlan.FolderRefusal("", system));
        Assert.NotNull(CollectionPlan.FolderRefusal("colectare", system));
        Assert.NotNull(CollectionPlan.FolderRefusal(@"\\server\share", system));
        Assert.NotNull(CollectionPlan.FolderRefusal(Path.Combine(_dir, "Windows", "audit"), system));
        Assert.NotNull(CollectionPlan.FolderRefusal(Path.Combine(_dir, "x", "..", "Windows"), system));
        var link = Path.Combine(_dir, "legatura");
        Directory.CreateSymbolicLink(link, Directory.CreateDirectory(Path.Combine(_dir, "tinta")).FullName);
        Assert.Contains("legătură", CollectionPlan.FolderRefusal(Path.Combine(link, "audit"), system));
        Assert.Null(CollectionPlan.FolderRefusal(Path.Combine(_dir, "audit"), system));
    }

    [Fact]
    public void The_result_lists_every_row_of_the_manifest_with_sizes_hashes_and_errors()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "12-2026", "PC_LAB-PC")).FullName;
        File.WriteAllText(Path.Combine(folder, "netstat.csv"), "12345");
        var manifest = Path.Combine(folder, "manifest.csv");
        var sha = new string('a', 64);
        File.WriteAllText(manifest, "\"Section\",\"Status\",\"Detail\",\"File\",\"SHA256\",\"TimeUtc\"\n" +
            $"\"Conexiuni TCP\",\"OK\",\"3 randuri\",\"netstat.csv\",\"{sha}\",\"t\"\n" +
            "\"EVTX Security\",\"ERROR\",\"acces refuzat\",\"\",\"\",\"t\"\n" +
            "\"Sesiuni\",\"UNAVAILABLE\",\"lipsă\",\"\",\"\",\"t\"\n");
        var log = new[] { "[Collector] OK: Conexiuni TCP", $"[Collector] Gata: 1 sectiuni OK. Manifest: {manifest}" };
        var text = CollectionPlan.Result(log, _dir);
        Assert.Contains($"Conexiuni TCP: netstat.csv · 5 octeți · SHA-256 {sha}", text);
        Assert.Contains("EROARE · EVTX Security: acces refuzat", text);
        Assert.Contains("INDISPONIBIL · Sesiuni: lipsă", text);
        Assert.Contains("cu eroare: 1", text);
        Assert.Contains("nu există o listă", CollectionPlan.Result(["[ERROR] x"], _dir));
        Assert.Contains("nu este în folderul ales", CollectionPlan.Result(log, Path.Combine(_dir, "altul")));
    }
}

/// <summary>The document records an overwrite operation; it was offered as an "official certificate".</summary>
public sealed class OverwriteReportWordingTests
{
    [Fact]
    public void The_button_the_dialog_and_the_file_name_say_overwrite_report_not_certificate()
    {
        var page = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "ChainOfCustodyView.xaml"));   // wave 7: the button moved here
        Assert.Contains("Raport de suprascriere (PDF)", page);
        Assert.DoesNotContain("certificat PDF", page);
        var vm = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        var start = vm.IndexOf("private async Task SanitizeMediaAndGenerateCertPdfAsync()", StringComparison.Ordinal);
        var method = vm[start..vm.IndexOf("private void UpdateStorylineAndAptAttribution", start, StringComparison.Ordinal)];
        Assert.Contains("Raport_suprascriere_", method);
        Assert.DoesNotContain("Certificat_", method);
        Assert.DoesNotContain("Certificatul", method);
        Assert.DoesNotContain("Oficial", method);
    }
}
