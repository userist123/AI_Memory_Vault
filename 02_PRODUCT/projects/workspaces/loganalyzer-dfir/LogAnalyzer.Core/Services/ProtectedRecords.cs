using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Where the application keeps its work log and the provenance ledger, which name evidence files, cases and alerts: a folder of its protected data folder (%ProgramData%\LogAnalyzer), that
    /// only SYSTEM and the administrators can open (<see cref="LogAnalyzer.Dfir.IO.DataRootGuard"/> makes and tightens it before anything is written). Versions before 23.12.2026 wrote them
    /// beside the program, in Program Files, where every account can read them (review R18C, finding 5): what is there is taken over at the first start.
    /// </summary>
    internal static class ProtectedRecords
    {
        internal const string LedgerFileName = "provenance_ledger.json", LogFolderName = "AuditLogs", LogFilePattern = "SOC_Audit_????????.log";

        private const long MostBytes = 512L << 20;

        /// <summary>One folder per edition, as each had its own beside its program: two editions on one station do not write in the same ledger.</summary>
        internal static string Folder => Path.Combine(Path.GetDirectoryName(AuthService.DefaultDir)!, LogFolderName, AppDomain.CurrentDomain.FriendlyName);

        /// <summary>
        /// Moves into <paramref name="folder"/> what an older version wrote beside the program. A file that cannot be moved now (no rights, held open) stays where it is, whole, and the next start
        /// tries again. Returns how many were moved and, for each one left, its name with the reason.
        /// </summary>
        internal static (int Moved, IReadOnlyList<string> Left) TakeOver(string program, string folder)
        {
            int moved = 0, patience = 20;
            var left = new List<string>();
            void Try(string what, Action action)
            {
                try { action(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left.Add($"{Path.GetFileName(what.TrimEnd('/', '\\'))} ({ErrorText.Of(ex).TrimEnd('.')})"); }
            }
            void Take(string from, string pattern)
            {
                foreach (var file in Directory.GetFiles(from, pattern).Where(f => new FileInfo(f).LinkTarget is null).Order(StringComparer.OrdinalIgnoreCase))
                    Try(file, () => { Move(file, folder, ref patience); moved++; });
            }
            var logs = Path.Combine(program, LogFolderName);
            Try(logs, () =>
            {
                if (!Directory.Exists(logs) || new DirectoryInfo(logs).LinkTarget is not null) return;            // a link is neither followed nor removed
                Take(logs, LogFilePattern);
                if (!Directory.EnumerateFileSystemEntries(logs).Any()) Directory.Delete(logs);
            });
            Try(program, () => Take(program, "provenance_ledger*.json*"));
            return (moved, left);
        }

        /// <summary>
        /// A new file written in the new folder, so that it gets the rights of that folder (a file moved inside one volume keeps the rights it had), and only then the old one deleted. The old one is held
        /// meanwhile: no line can be added to it between the copy and the deletion.
        /// </summary>
        private static void Move(string old, string folder, ref int patience)
        {
            using var held = Hold(old, ref patience);
            if (held.Length > MostBytes) throw new IOException($"are peste {MostBytes >> 20} MB");
            var content = new byte[held.Length];
            held.ReadExactly(content);
            Directory.CreateDirectory(folder);
            var target = FreeName(Path.Combine(folder, Path.GetFileName(old)), content);
            if (target is not null)
            {
                var copy = target + ".preluare";
                using (var written = new FileStream(copy, FileMode.Create, FileAccess.Write, FileShare.None)) { written.Write(content); written.Flush(flushToDisk: true); }
                if (!File.ReadAllBytes(copy).AsSpan().SequenceEqual(content)) throw new IOException("copia nu este la fel cu originalul");
                File.SetCreationTimeUtc(copy, File.GetCreationTimeUtc(old));                   // an old record keeps its date
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(old));
                File.Move(copy, target);
            }
            File.Delete(old);
        }

        /// <summary>
        /// The name in the new folder: its own when it is free, null when the file there already starts with this content (a move that was interrupted before the deletion), otherwise another one beside it:
        /// two histories are never joined and none is written over.
        /// </summary>
        private static string? FreeName(string wanted, byte[] content)
        {
            // the ledger is one JSON list: the entries added after the move stand before its closing bracket
            var start = content.AsSpan().TrimEnd("]\r\n "u8);
            for (int i = 0; ; i++)
            {
                var name = i == 0 ? wanted : Path.Combine(Path.GetDirectoryName(wanted)!, $"{Path.GetFileNameWithoutExtension(wanted)}.anterior-{i}{Path.GetExtension(wanted)}");
                if (!File.Exists(name)) return name;
                if (File.ReadAllBytes(name).AsSpan().StartsWith(start)) return null;
            }
        }

        /// <summary>
        /// The old file, for this process alone; with a short wait (two seconds for all the files together), because the antivirus may still read what the installer has just written.
        /// </summary>
        private static FileStream Hold(string path, ref int patience)
        {
            while (true)
                try { return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete); }
                catch (IOException ex) when (patience > 0 && ex is not (FileNotFoundException or DirectoryNotFoundException)) { patience--; Thread.Sleep(100); }
        }
    }
}
