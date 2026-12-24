using System.Text.Json;
using Xunit;

namespace LogAnalyzer.Edition.Tests;

/// <summary>
/// R18C-6: DOTNET_STARTUP_HOOKS names an assembly that .NET loads before the first line of a program. Any program of the user can set that variable, and LogAnalyzer runs with
/// administrator rights, so the shipped applications are built without it. The published single file carries the same runtime configuration.
/// </summary>
public sealed class StartupHookTests
{
    [Theory]
    [InlineData("StandaloneOutput", "LogAnalyzer.Standalone")]
    [InlineData("NetworkOutput", "LogAnalyzer.Retea")]
    [InlineData("InternetOutput", "LogAnalyzer.Internet")]
    public void No_edition_loads_an_assembly_named_by_a_variable_of_the_user(string output, string name)
    {
        var path = Path.Combine(BuildOutputInspector.Output(output), name + ".runtimeconfig.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(json.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties").TryGetProperty("System.StartupHookProvider.IsSupported", out var hooks), path);
        Assert.Equal(JsonValueKind.False, hooks.ValueKind);
    }
}
