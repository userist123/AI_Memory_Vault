using LogAnalyzer.Dfir.Windows.Policy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A policy file comes from outside (stick, e-mail) and is read by an elevated process: it is read whole only up to a limit.</summary>
public sealed class PolicyImportSizeTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "ladfir_polsize_" + Guid.NewGuid().ToString("N") + ".pol");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void A_file_at_the_limit_is_read_whole_and_one_byte_more_is_refused_with_the_limit_named()
    {
        var bytes = Enumerable.Range(0, 200_000).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(_file, bytes);
        Assert.Equal(bytes, PolicyWorkbench.ReadCapped(_file, bytes.Length));
        var ex = Assert.Throws<FormatException>(() => PolicyWorkbench.ReadCapped(_file, bytes.Length - 1));
        Assert.Contains("limita", ex.Message);
        Assert.DoesNotContain(Path.GetTempPath(), ex.Message);   // the name of the file, not the path
    }

    [Fact]
    public void Opening_a_policy_never_reads_a_file_without_a_limit()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var code = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.Dfir.Windows", "Policy", "PolicyWorkbench.cs"));
        Assert.DoesNotContain("File.ReadAllBytes(", code);
        Assert.DoesNotContain("File.ReadAllText(", code);
    }
}
