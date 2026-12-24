using System.IO;

namespace LogAnalyzer.Core.Services
{
    /// <summary>The size of the working database: the file and, when SQLite keeps one, its „-wal” file, which holds what was written last.</summary>
    public static class DatabaseFileSize
    {
        public static string Text(string databasePath)
        {
            long bytes = 0;
            foreach (var file in new[] { databasePath, databasePath + "-wal" })
                if (new FileInfo(file) is { Exists: true } info) bytes += info.Length;
            return $"{LogAnalyzer.Dfir.Language.RoText.Number(bytes / (1024.0 * 1024.0), "F1")} MB";
        }
    }
}
