using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Response.Collection;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// R18C-6: a variable of the user (or a module put in his Documents\WindowsPowerShell\Modules under the name of one the script uses) must not bring foreign code
    /// into the elevated PowerShell started for the collection.
    /// </summary>
    public sealed class PowerShellChildEnvironmentTests
    {
        [Fact]
        public void The_elevated_PowerShell_takes_modules_only_from_its_own_folder_and_no_inherited_profiler()
        {
            // values without effect on a program started by another test at the same time: a profiler is loaded only when COR_ENABLE_PROFILING is 1
            string[] profiler = ["COR_ENABLE_PROFILING", "COR_PROFILER_PATH", "COMPLUS_LA_TEST"];
            foreach (var name in profiler) Environment.SetEnvironmentVariable(name, "0");
            try
            {
                var powershell = Path.Combine(Path.GetTempPath(), "v1.0", "powershell.exe");
                var child = PowerShellAuditCollector.BuildStartInfo(powershell, "AuditCollector.ps1", "PC", "out", "LAB-PC").Environment;
                Assert.Equal(Path.Combine(Path.GetTempPath(), "v1.0", "Modules"), child["PSModulePath"]);
                Assert.DoesNotContain(child.Keys, k => profiler.Contains(k, StringComparer.OrdinalIgnoreCase));
                Assert.Contains(child.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));   // the rest of the environment stays
            }
            finally
            {
                foreach (var name in profiler) Environment.SetEnvironmentVariable(name, null);
            }
        }
    }
}
