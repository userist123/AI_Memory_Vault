using System.Text;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T2-30 (who asked for the remote collection), the script's quoting and encoding, and the PCA lists of Windows 11.</summary>
public sealed class RemoteCollectionPcaAndOperatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ladfir_pca_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private CaseWorkspace NewCase() => CaseWorkspace.Create(Path.Combine(_root, "case"), new CaseInfo { CaseId = "CASE-PCA", Name = "pca", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });

    [Fact]
    public void The_request_and_the_script_name_the_signed_in_person_and_the_Windows_account_apart()
    {
        var (req, sha) = RemoteCollection.Authorize(NewCase(), "PC01", "popescu", "test", ["prefetch"], windowsAccount: @"LAB-PC\user");
        Assert.Equal(("popescu", @"LAB-PC\user"), (req.Operator, req.WindowsAccount));
        var script = RemoteCollection.PackageScript(req, sha);
        Assert.Contains("| operator popescu", script);
        Assert.Contains(@"Cont Windows al statiei pe care s-a creat cererea: LAB-PC\user", script);
    }

    /// <summary>Windows PowerShell treats typographic quotes as string quotes, whatever the encoding; and the diacritics need the BOM the application writes.</summary>
    [Fact]
    public void The_script_has_no_typographic_quote_and_the_application_writes_it_with_a_BOM()
    {
        var (req, sha) = RemoteCollection.Authorize(NewCase(), "PC01", "popescu", "test", [.. RemoteCollection.KnownArtifacts, .. RemoteCollection.OptionalArtifacts]);
        var script = RemoteCollection.PackageScript(req, sha);
        Assert.DoesNotContain(script, c => c is >= '\u2018' and <= '\u201F');

        var src = File.ReadAllText(Path.Combine(AppDir(), "ViewModels", "InvestigationViewModel.cs"));
        Assert.Contains("File.WriteAllText(dlg.FileName, RemoteCollection.PackageScript(req, sha), new System.Text.UTF8Encoding(true));", src);
        var file = Path.Combine(_root, "c.ps1");
        File.WriteAllText(file, script, new UTF8Encoding(true));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(file).Take(3));
    }

    private static string AppDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App"))) d = d.Parent;
        return Path.Combine(d!.FullName, "LogAnalyzer.App");
    }

    [Fact]
    public void The_package_takes_the_PCA_lists_and_the_import_types_them_by_their_exact_path()
    {
        Assert.Contains("pca", RemoteCollection.KnownArtifacts);
        var (req, sha) = RemoteCollection.Authorize(NewCase(), "PC01", "popescu", "test", ["pca"]);
        var script = RemoteCollection.PackageScript(req, sha);
        foreach (var name in PcaLaunchParser.FileNames) Assert.Contains($"'{name}'", script);
        Assert.Contains("function Copy-GuardedFile", script);
        foreach (var name in PcaLaunchParser.FileNames)
        {
            Assert.Null(RemoteCollection.UnauthorizedFile("files/Pca/" + name, ["pca"]));
            Assert.NotNull(RemoteCollection.UnauthorizedFile("files/Pca/" + name, ["prefetch"]));
            Assert.Equal(PcaLaunchParser.SourceTypeOf(name), RemoteCollection.ImportKind("files/Pca/" + name, "unused"));
        }
        Assert.Equal("file", RemoteCollection.ImportKind("files/Pca/other.txt", "unused"));
        Assert.Equal("file", RemoteCollection.ImportKind("files/Pca/sub/PcaAppLaunchDic.txt", "unused"));
    }
}
