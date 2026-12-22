using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// The only way the application shows a file or a folder to the user. The application runs elevated, so nothing is started through file
    /// associations or the PATH: always %WINDIR%\explorer.exe by its full path, which hands the request to the desktop shell (the viewer does not
    /// inherit the elevated token). A path is accepted only when it is a full local path (a network path only when the caller says it works with
    /// one), without quotes, relative segments or a URL / shell scheme, and it exists. Every method returns null or the reason, and never throws.
    /// </summary>
    public static class ShellOpen
    {
        /// <summary>Documents the application writes that may be opened; .html and .zip are only shown in their folder.</summary>
        private static readonly string[] OpenExtensions = [".pdf", ".csv", ".txt", ".json"];
        private static readonly string[] RevealOnlyExtensions = [".html", ".zip"];

        private enum Kind { Reveal, Folder, Document }

        /// <summary>Opens the folder of the file with the file selected.</summary>
        public static string? RevealFile(string path, bool allowUnc = false) => Run(path, Kind.Reveal, allowUnc);

        public static string? OpenFolder(string path, bool allowUnc = false) => Run(path, Kind.Folder, allowUnc);

        /// <summary>Opens a document of a kind the application writes; an .html or .zip file is revealed instead; any other extension is refused.</summary>
        public static string? OpenDocument(string path, bool allowUnc = false) => Run(path, Kind.Document, allowUnc);

        private static string? Run(string path, Kind kind, bool allowUnc)
        {
            try
            {
                var psi = Build(path, (int)kind, allowUnc, Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.SystemDirectory, out var refused);
                if (psi is null) return refused;
                Process.Start(psi)?.Dispose();
                return null;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return $"Nu s-a putut deschide: {ex.Message}";
            }
        }

        /// <summary>The longest path Explorer takes (MAX_PATH without the terminating zero).</summary>
        internal const int MaxExplorerPath = 259;

        /// <summary>Why the text of a path is not accepted, or null. <paramref name="windows"/>: apply the Windows drive / UNC forms (tests run elsewhere too).</summary>
        internal static string? PathProblem(string? path, bool allowUnc, bool windows)
        {
            const string Refused = "Calea nu a fost deschisă: ";
            if (string.IsNullOrWhiteSpace(path)) return Refused + "lipsește.";
            if (path.Any(c => c == '"' || char.IsControl(c))) return Refused + "conține caractere nepermise.";
            var unc = path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
            if (unc)
            {
                if (path.Length < 3 || path[2] is '?' or '.') return Refused + "este o cale de dispozitiv.";
                // an elevated Explorer on \\server\share would present the administrator's credentials to that server
                if (!allowUnc) return Refused + "este o cale de rețea, iar aplicația rulează ca administrator. Deschideți-o dintr-un Explorer pornit normal.";
            }
            else
            {
                var full = windows
                    ? path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'
                    : path.StartsWith('/');
                if (!full) return Refused + "nu este o cale completă de pe disc.";
            }
            // after the drive letter a colon is an alternate data stream or a scheme
            if (windows && path.IndexOf(':', unc ? 0 : 2) >= 0) return Refused + "conține caractere nepermise.";
            if (windows && path.Length > MaxExplorerPath)
                return Refused + $"are {path.Length} de caractere, iar Explorer acceptă cel mult {MaxExplorerPath}. Calea completă: {path}";
            var parts = path.Split(windows ? ['\\', '/'] : new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(p => p is "." or "..")) return Refused + "conține segmente relative.";
            if (windows && parts.Any(p => p.EndsWith('.') || p.EndsWith(' '))) return Refused + "un nume se termină cu punct sau spațiu.";
            return null;
        }

        /// <summary>The process to start (kind: 0 reveal, 1 folder, 2 document), or null with the reason.</summary>
        internal static ProcessStartInfo? Build(string path, int kind, bool allowUnc, string windowsDirectory, string systemDirectory, out string? refused)
        {
            refused = PathProblem(path, allowUnc, OperatingSystem.IsWindows());
            if (refused is not null) return null;
            if (!Path.IsPathFullyQualified(windowsDirectory)) { refused = "Nu s-a putut deschide: folderul Windows nu a fost determinat."; return null; }
            var isFolder = (Kind)kind == Kind.Folder;
            if (isFolder ? !Directory.Exists(path) : !File.Exists(path))
            {
                refused = isFolder ? $"Folderul nu există: {path}." : $"Fișierul nu există: {path}.";
                return null;
            }
            var reveal = (Kind)kind == Kind.Reveal;
            if ((Kind)kind == Kind.Document)
            {
                var extension = Path.GetExtension(path);
                if (RevealOnlyExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) reveal = true;
                else if (!OpenExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    refused = $"Acest tip de fișier nu se deschide din aplicație: {path}.";
                    return null;
                }
            }
            var target = isFolder && path.TrimEnd('\\', '/') is { Length: > 2 } trimmed ? trimmed : path;
            return new ProcessStartInfo(Path.Combine(windowsDirectory, "explorer.exe"))
            {
                Arguments = reveal ? $"/select,\"{target}\"" : $"\"{target}\"",
                UseShellExecute = false,
                WorkingDirectory = systemDirectory,
            };
        }
    }
}
