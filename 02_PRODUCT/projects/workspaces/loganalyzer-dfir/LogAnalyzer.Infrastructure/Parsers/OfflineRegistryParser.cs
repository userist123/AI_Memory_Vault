using System.IO;
using DiscUtils.Registry;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Services;
using System.Runtime.Versioning; // Adăugat pentru managementul platformei

namespace LogAnalyzer.Infrastructure.Parsers;

// Această etichetă oprește avertismentele CA1416, garantând compilatorului că rulăm pe Windows
[SupportedOSPlatform("windows")]
public class OfflineRegistryParser : IRegistryParser
{
    public IEnumerable<RegistryArtifact> ParseNtUserDat(string hivePath)
    {
        using var fs = new FileStream(hivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var registry = new RegistryHive(fs);
        var root = registry.Root;

        var runKey = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (runKey != null)
        {
            foreach (var valName in runKey.GetValueNames())
            {
                var valData = runKey.GetValue(valName)?.ToString() ?? string.Empty;
                yield return new RegistryArtifact
                {
                    HiveType = "Hive Binar (.DAT)",
                    Category = "Persistență",
                    KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run",
                    ValueName = valName,
                    ValueData = valData,
                    SuspicionLevel = Level(@"Software\Microsoft\Windows\CurrentVersion\Run", valName, valData)
                };
            }
        }
    }

    public IEnumerable<RegistryArtifact> ParseRegFile(string filePath)
    {
        string currentKey = string.Empty;
        
        foreach (var line in File.ReadLines(filePath))
        {
            string trimLine = line.Trim();
            
            if (string.IsNullOrWhiteSpace(trimLine) || trimLine.StartsWith(";") || trimLine.StartsWith("Windows Registry")) 
                continue;

            if (trimLine.StartsWith("[") && trimLine.EndsWith("]"))
            {
                currentKey = trimLine.Trim('[', ']');
                continue;
            }

            if (!string.IsNullOrEmpty(currentKey) && trimLine.Contains("="))
            {
                int eqIndex = trimLine.IndexOf('=');
                if (eqIndex > 0)
                {
                    string valName = trimLine.Substring(0, eqIndex).Trim('"');
                    string valData = trimLine.Substring(eqIndex + 1);

                    bool run = IsRunKey(currentKey);

                    var artifact = new RegistryArtifact
                    {
                        HiveType = "Export Text (.REG)",
                        Category = run ? "Persistență" : "Configurație",
                        KeyPath = currentKey,
                        ValueName = valName,
                        ValueData = valData.Trim('"'),
                        SuspicionLevel = "Info"
                    };
                    if (run) artifact.SuspicionLevel = Level(currentKey, valName, LogAnalyzer.Infrastructure.AnalysisEngine.Text(artifact));
                    yield return artifact;
                }
            }
        }
    }

    private static bool IsRunKey(string key)
    {
        var path = "\\" + key.TrimEnd('\\');
        return new[] { @"\CurrentVersion\Run", @"\CurrentVersion\RunOnce", @"\CurrentVersion\Policies\Explorer\Run" }.Any(end => path.EndsWith(end, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The level of a Run value is the one the shared rule gives its command; a program from AppData or Temp alone is ordinary (OneDrive, Teams).</summary>
    private static string Level(string key, string name, string command) =>
        EventRules.JudgeRunValue(key, name, command) is { Rank: >= 2 } judged ? judged.Severity : "Info";
}
