using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The answer of „Verifică fișierele instalate”: one sentence, and the files it is about.</summary>
    /// <param name="Same">Every file that could be compared is the one of the package. False also when nothing could be compared.</param>
    /// <param name="Compared">How many files the list of the package names; 0 = nothing could be compared.</param>
    /// <param name="Differences">How many differences there are; <paramref name="Details"/> names only the first ones.</param>
    public sealed record InstalledCheck(bool Same, string Sentence, IReadOnlyList<string> Details, int Compared = 0, int Differences = 0);

    /// <summary>
    /// The files of the program folder against the list that came with them in the package (<see cref="ListName"/>), and the native libraries against the list inside the
    /// program (the check made at each start). It reads only. The list lies beside the files, so a match says that nothing changed since the installation;
    /// who made the package is said by the signature of the program.
    /// </summary>
    public static class InstalledFiles
    {
        public const string ListName = "SHA256SUMS";
        internal const int ShownDetails = 20;
        private static readonly Regex Line = new(@"^(?<hash>[0-9A-Fa-f]{64}) [* ](?<file>[^*?""<>|:\r\n]+)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        public static InstalledCheck Check(string directory) => Check(directory, NativeLibraries(directory));

        internal static InstalledCheck Check(string directory, NativeManifestCheck libraries)
        {
            var (same, compared, details) = Compare(directory, out var problem);
            var libraryText = !libraries.Checked ? "" : libraries.Ok ? " Bibliotecile native corespund listei din program." : " Bibliotecile native nu corespund listei din program.";
            if (!libraries.Ok) details = [.. libraries.Problems.Select(p => "bibliotecă: " + p), .. details];
            var shown = details.Count <= ShownDetails ? details : [.. details.Take(ShownDetails), $"și încă {details.Count - ShownDetails}"];
            if (problem is not null) return new(false, problem + libraryText, shown, 0, details.Count);
            var verdict = same
                ? $"Toate cele {RoText.Count(compared, "fișier", "fișiere")} din lista pachetului sunt neschimbate de la instalare."
                : "Unele fișiere nu mai sunt cele din pachet. Reinstalați aplicația din pachetul original, apoi verificați din nou.";
            return new(same && libraries.Ok, verdict + libraryText + " Lista stă lângă program: cine a făcut pachetul se vede din semnătura programului.", shown, compared, details.Count);
        }

        private static (bool Same, int Compared, IReadOnlyList<string> Details) Compare(string directory, out string? problem)
        {
            problem = null;
            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var list = Path.Combine(directory, ListName);
                if (!File.Exists(list))
                {
                    problem = "Lista fișierelor din pachet (SHA256SUMS) nu este în folderul programului, deci fișierele nu se pot compara cu pachetul.";
                    return (false, 0, []);
                }
                foreach (var raw in File.ReadAllLines(list))
                {
                    if (raw.Length == 0) continue;
                    if (Line.Match(raw) is not { Success: true } m || Unsafe(m.Groups["file"].Value) || !expected.TryAdd(m.Groups["file"].Value.Replace('\\', '/'), m.Groups["hash"].Value))
                    {
                        problem = "Lista fișierelor din pachet (SHA256SUMS) este deteriorată sau a fost schimbată, deci fișierele nu se pot compara cu ea.";
                        return (false, 0, []);
                    }
                }
                if (expected.Count == 0)
                {
                    problem = "Lista fișierelor din pachet (SHA256SUMS) este goală, deci fișierele nu se pot compara.";
                    return (false, 0, []);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = "Lista fișierelor din pachet nu a putut fi citită: " + ErrorText.Of(ex);
                return (false, 0, []);
            }

            var different = new List<string>();
            foreach (var (file, hash) in expected)
            {
                try
                {
                    var path = Path.Combine(directory, file);
                    if (!File.Exists(path)) { different.Add("lipsește: " + file); continue; }
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase)) different.Add("schimbat: " + file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { different.Add("nu a putut fi citit: " + file); }
            }
            // a program or library that is not in the package is named; the licence, the settings and other files a person adds are not programs
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                             .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll" or ".sys" or ".ps1" or ".bat" or ".cmd"))
                {
                    var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                    if (!expected.ContainsKey(relative)) different.Add("nu era în pachet: " + relative);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { different.Add("folderul programului nu a putut fi citit în întregime: " + ErrorText.Of(ex)); }
            return (different.Count == 0, expected.Count, different);
        }

        /// <summary>The list may name only files under the program folder.</summary>
        private static bool Unsafe(string file) => Path.IsPathRooted(file) || file.StartsWith('\\') || file.Split('/', '\\').Any(part => part is ".." or "." or "");

        /// <summary>The same check as at start (App.xaml.cs), here only to be told.</summary>
        private static NativeManifestCheck NativeLibraries(string directory)
        {
            string? embedded = null;
            using (var s = typeof(InstalledFiles).Assembly.GetManifestResourceStream(NativeLibraryManifest.ResourceName))
                if (s is not null) using (var r = new StreamReader(s)) embedded = r.ReadToEnd();
#pragma warning disable IL3000 // Location is empty exactly when running as a single-file bundle.
            var location = typeof(InstalledFiles).Assembly.Location;
#pragma warning restore IL3000
#if DEBUG
            const bool debugBuild = true;
#else
            const bool debugBuild = false;
#endif
            return NativeLibraryManifest.VerifyInstall(directory, embedded, debugBuild, singleFile: location.Length == 0, location.Length == 0 ? null : Path.GetFileName(location));
        }
    }
}
