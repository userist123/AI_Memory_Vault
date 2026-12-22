using System;
using System.IO;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The user guide shipped as a page is the one .html the application opens; every other page stays reveal-only.</summary>
public sealed class ProductGuideTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-guide-" + Guid.NewGuid().ToString("N"));
    public ProductGuideTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Guide(string? folder = null)
    {
        var docs = Directory.CreateDirectory(folder ?? Path.Combine(_dir, "docs")).FullName;
        var path = Path.Combine(docs, ProductGuide.FileName);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void Without_the_page_the_guide_does_not_exist_and_nothing_is_started()
    {
        Assert.False(ProductGuide.ExistsIn(_dir));
        Assert.Null(ShellOpen.BuildProductDocument(ProductGuide.FileName, _dir, _dir, _dir, out var refused));
        Assert.Contains("nu există", refused);
    }

    [Fact]
    public void The_guide_of_the_application_folder_is_opened_through_explorer()
    {
        var path = Guide();
        Assert.True(ProductGuide.ExistsIn(_dir));
        var psi = ShellOpen.BuildProductDocument(ProductGuide.FileName, _dir, _dir, _dir, out var refused)!;
        Assert.Null(refused);
        Assert.Equal(Path.Combine(_dir, "explorer.exe"), psi.FileName);
        Assert.Equal($"\"{path}\"", psi.Arguments);
        Assert.False(psi.UseShellExecute);
    }

    [Theory]
    [InlineData("Raport.html")]
    [InlineData("ghid_de_utilizare.html")]
    [InlineData("../GHID_DE_UTILIZARE.html")]
    [InlineData("docs/GHID_DE_UTILIZARE.html")]
    public void Only_a_name_of_the_fixed_list_is_accepted(string name)
    {
        Guide();
        File.WriteAllText(Path.Combine(_dir, "docs", "Raport.html"), "x");
        File.WriteAllText(Path.Combine(_dir, ProductGuide.FileName), "x");
        Assert.Null(ShellOpen.BuildProductDocument(name, _dir, _dir, _dir, out var refused));
        Assert.Contains("nu este un document al programului", refused);
    }

    [Fact]
    public void A_link_on_the_way_is_refused()
    {
        var elsewhere = Path.Combine(_dir, "altundeva");
        Guide(elsewhere);
        var app = Directory.CreateDirectory(Path.Combine(_dir, "app")).FullName;
        try { Directory.CreateSymbolicLink(Path.Combine(app, "docs"), elsewhere); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }   // Windows without the right to create links
        Assert.False(ProductGuide.ExistsIn(app));
        Assert.Null(ShellOpen.BuildProductDocument(ProductGuide.FileName, app, _dir, _dir, out var refused));
        Assert.Contains("legătură", refused);
    }

    [Fact]
    public void A_report_page_is_still_only_revealed()
    {
        var page = Guide();
        Assert.StartsWith("/select,", ShellOpen.Build(page, 2, false, _dir, _dir, out _)!.Arguments);
    }

    [Fact]
    public void The_guide_name_is_the_page_the_package_holds_and_the_about_window_offers_it()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        Assert.Contains($"'docs/{ProductGuide.FileName}'", File.ReadAllText(Path.Combine(root!, "eng", "Convert-PackageDocuments.ps1")));
        var xaml = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.App", "Views", "AboutWindow.xaml"));
        Assert.Contains("Content=\"Ghid de utilizare\" Click=\"Guide_Click\"", xaml);
        Assert.Contains("{Binding HasGuide,", xaml);
    }
}
