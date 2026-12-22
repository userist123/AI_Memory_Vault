using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review R3 finding 3: when the folder above is the problem, the message names it and its remedy, not the subfolder's.</summary>
public sealed class DataFolderMessageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-msg-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly FolderAclFacts Stranger = new("S-1-5-21-1-2-3-1001", []);

    [Fact]
    public void A_problem_of_the_folder_above_names_that_folder_and_keeps_the_imports()
    {
        var sets = Directory.CreateDirectory(Path.Combine(_root, "hashsets")).FullName;
        foreach (var text in new[]
        {
            HashSetLibrary.FolderTrustProblem(sets, _ => StoreAclResult.Ok, _ => Stranger),
            ThreatIntelStore.FolderProblemText(sets, _ => StoreAclResult.Ok, _ => Stranger),
        })
        {
            Assert.Contains($"Folderul care nu trece verificarea este {_root} (cel de deasupra)", text);
            Assert.DoesNotContain("reimporte", text);
        }
    }

    [Fact]
    public void A_problem_of_the_folder_itself_still_says_to_delete_and_import_again()
    {
        var sets = Directory.CreateDirectory(Path.Combine(_root, "hashsets")).FullName;
        var text = HashSetLibrary.FolderTrustProblem(sets, _ => new StoreAclResult(false, ["x: poate scrie"]), _ => new FolderAclFacts("S-1-5-32-544", []));
        Assert.Contains($"este {sets}:", text);
        Assert.Contains("să șteargă folderul", text);
    }
}
