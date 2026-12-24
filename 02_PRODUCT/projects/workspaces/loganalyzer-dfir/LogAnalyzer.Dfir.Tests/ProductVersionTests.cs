using Xunit;
using System.Reflection;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>One product version: Directory.Build.props (assemblies, exe file properties) and DfirInfo (cases, reports, release gate, SBOM).</summary>
public sealed class ProductVersionTests
{
    [Fact]
    public void Build_properties_and_DfirInfo_state_the_same_version()
    {
        var props = XDocument.Load(Path.Combine(TestRepo.Root(), "Directory.Build.props"));
        string Value(string name) => Assert.Single(props.Descendants(name)).Value;
        Assert.Equal(DfirInfo.ApplicationVersion, Value("Version"));
        Assert.Equal(DfirInfo.ApplicationVersion, Value("InformationalVersion"));
        Assert.Equal(DfirInfo.ApplicationVersion + ".0", Value("AssemblyVersion"));
        Assert.Equal(DfirInfo.ApplicationVersion + ".0", Value("FileVersion"));
        Assert.Equal("LogAnalyzer DFIR", Value("Product"));
    }

    [Fact]
    public void The_built_assembly_carries_the_version()
    {
        var assembly = typeof(DfirInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.StartsWith(DfirInfo.ApplicationVersion, informational);
        Assert.Equal(DfirInfo.ApplicationVersion + ".0", assembly.GetName().Version!.ToString());
    }
}

internal static class TestRepo
{
    /// <summary>The workspace folder: the first folder above the test output that holds Directory.Build.props.</summary>
    public static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) return d.FullName;
        throw new DirectoryNotFoundException("Directory.Build.props not found above " + AppContext.BaseDirectory);
    }
}
