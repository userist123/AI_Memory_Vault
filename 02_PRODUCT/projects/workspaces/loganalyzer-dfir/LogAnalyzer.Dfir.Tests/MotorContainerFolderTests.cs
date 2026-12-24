using LogAnalyzer.Dfir.Motor;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R15A, 22.12.2026: at its end the application removes the container of the engine with administrator rights, and its folder is in the profile of the person, where anybody who works
/// under that account can put a link. What Windows does with a link is not documented, so the application does not ask it to remove one.
/// </summary>
public sealed class MotorContainerFolderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-container-").FullName;
    private string Folder => Path.Combine(_dir, "Packages", "LogAnalyzer.Motor");
    private string Elsewhere => Directory.CreateDirectory(Path.Combine(_dir, "altundeva")).FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_folder_that_Windows_made_and_a_missing_one_are_removed_as_before()
    {
        Assert.False(MotorProcess.LeadsElsewhere(Folder));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "AC", "Temp")).FullName, "x.tmp"), "");
        Assert.False(MotorProcess.LeadsElsewhere(Folder));
    }

    [Theory]
    [InlineData("Packages")]
    [InlineData("Packages/LogAnalyzer.Motor")]
    [InlineData("Packages/LogAnalyzer.Motor/AC")]
    [InlineData("Packages/LogAnalyzer.Motor/AC/Temp/x")]
    public void A_link_in_the_way_or_inside_stops_the_removal_also_when_it_leads_nowhere(string at)
    {
        var link = Path.Combine(_dir, Path.Combine(at.Split('/')));
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (at == "Packages") Directory.CreateDirectory(Path.Combine(Elsewhere, "LogAnalyzer.Motor"));
        Directory.CreateSymbolicLink(link, Elsewhere);
        Assert.True(MotorProcess.LeadsElsewhere(Folder));

        if (at == "Packages") return;
        Directory.Delete(Elsewhere, true);
        Assert.True(MotorProcess.LeadsElsewhere(Folder));
    }

    [Fact]
    public void The_look_comes_before_the_removal()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "LogAnalyzer.slnx"))) d = d.Parent;
        var removals = Directory.EnumerateFiles(d.FullName, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj" or "_recovered") && !f.EndsWith("Tests.cs", StringComparison.Ordinal))
            .SelectMany(File.ReadLines).Where(l => l.Contains("DeleteAppContainerProfile(", StringComparison.Ordinal) && !l.Contains("extern", StringComparison.Ordinal)).ToList();
        Assert.Contains("LeadsElsewhere(ContainerFolder) ? ContainerLeftInPlace : MotorNative.DeleteAppContainerProfile(ContainerName)", Assert.Single(removals));
    }
}
