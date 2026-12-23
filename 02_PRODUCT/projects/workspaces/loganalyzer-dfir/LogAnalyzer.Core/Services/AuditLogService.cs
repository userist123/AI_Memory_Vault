using System;
using System.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>The work log of the application, one file a day, in its protected data folder (<see cref="ProtectedRecords"/>): it names evidence files, cases and alerts.</summary>
    public class AuditLogService
    {
        private readonly string _logFile;
        private static readonly object _lock = new object();

        public AuditLogService() : this(ProtectedRecords.Folder, AppDomain.CurrentDomain.BaseDirectory) { }

        /// <param name="folder">Where the log is written; made at the first line.</param>
        /// <param name="program">The folder of the program, where the versions before wrote it: what is there is moved first, and the log says so. Null = there is no such place.</param>
        public AuditLogService(string folder, string? program = null)
        {
            _logFile = Path.Combine(folder, $"SOC_Audit_{DateTime.Now:yyyyMMdd}.log");
            if (program is null) return;
            var (moved, left) = ProtectedRecords.TakeOver(program, folder);
            try
            {
                if (moved > 0) LogAction("records.moved", $"Jurnalul de lucru și registrul versiunii de dinainte: {RoText.Count(moved, "fișier mutat", "fișiere mutate")} din {program} în {folder}");
                if (left.Count > 0) LogAction("records.not_moved", $"Rămase lângă program ({program}), unde le poate citi orice cont; se încearcă din nou la următoarea pornire: {string.Join("; ", left)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }          // the log cannot be written at all: the first action says it to who asked for it
        }

        public void LogAction(string actionType, string details)
        {
            lock (_lock)
            {
                string logEntry = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss UTC}] [{actionType}] {details}{Environment.NewLine}";
                LogAnalyzer.Dfir.IO.SharedAppend.WriteText(_logFile, logEntry);
            }
        }
    }
}