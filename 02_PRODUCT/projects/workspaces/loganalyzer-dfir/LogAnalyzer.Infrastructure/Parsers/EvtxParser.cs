using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Runtime.Versioning;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Infrastructure
{
    public class EvtxParser : IEventParser
    {
        /// <summary>Records that could not be read in the last parsed file.</summary>
        public int LastMalformedRecords { get; private set; }

        /// <summary>
        /// What the chunks of the last file show: corrupt ones (a repaired copy was parsed), headers that count other records than the chunk has, records in a chunk that calls itself
        /// empty, no checksums. Empty = nothing of these.
        /// </summary>
        public string LastRepairNote { get; private set; } = "";

        /// <summary>
        /// How many old records are left in the last parsed file from the time before the full log was written again from its beginning. Nothing is missing because of them, so they are no
        /// problem of the reading, but they are always said. Empty = none.
        /// </summary>
        public string LastOlderNote { get; private set; } = "";

        /// <summary>The records the valid chunks of the last parsed file announce: what the reading is measured against. 0 = the file does not say.</summary>
        public long LastAnnouncedRecords { get; private set; }

        public IEnumerable<ParsedEvent> ParseEvtxFile(string filePath)
        {
            if (!File.Exists(filePath)) yield break;

            // Suprimăm avertismentul CA1416 care indică faptul că librăria e doar pentru Windows
            #pragma warning disable CA1416 
            LastMalformedRecords = 0;
            LastRepairNote = LastOlderNote = "";
            LastAnnouncedRecords = 0;
            string? work = null;     // security audit #14: a repaired copy lives in a work folder (case or per-user), never %TEMP%, and is deleted after reading
            try
            {
            var chunks = EvtxRepair.Inspect(filePath);
            LastOlderNote = EvtxRepair.Older(chunks) ?? "";
            var damaged = chunks.Where(c => c.Damaged).ToList();
            var notes = new List<string>();
            var name = Path.GetFileName(filePath);
            if (damaged.Count > 0)
            {
                // One corrupt chunk makes the Windows API reject the file: parse a repaired copy (original untouched).
                work = WorkFolders.NewWorkDirectory(filePath, "evtx_repair");
                var repaired = Path.Combine(work, name);
                var r = EvtxRepair.Repair(filePath, repaired);
                var numbered = damaged.Where(c => c.FirstRecordId >= 0 && c.LastRecordId >= c.FirstRecordId && c.LastRecordId > 0).ToList();
                notes.Add($"{damaged.Count} chunk-uri corupte eliminate ({r.KeptChunks}/{r.TotalChunks} păstrate); " + (numbered.Count == 0
                    ? "ce înregistrări lipsesc nu se știe"
                    : "lipsesc RecordID " + string.Join(", ", numbered.Take(10).Select(c => $"{c.FirstRecordId}–{c.LastRecordId}")) + (numbered.Count > 10 ? $" și încă {numbered.Count - 10} intervale" : "")));
                filePath = repaired;
            }
            notes.AddRange(new[] { EvtxRepair.Miscounted(chunks), EvtxRepair.Hidden(chunks), EvtxRepair.Unchecked(chunks) }.OfType<string>());
            LastRepairNote = string.Join("; ", notes);
            LastAnnouncedRecords = Announced(chunks);
            var descriptions = new EventDescriptions();
            var log = new PartedLog<ParsedEvent>(() => new WindowsLogReader(filePath, descriptions), ev => ev.XmlData ?? "", name,
                LogParts.Readers(Environment.ProcessorCount, LastAnnouncedRecords));
            try { foreach (var ev in log.Records()) yield return ev; }
            finally { LastMalformedRecords = log.Unreadable; }
            }
            finally { WorkFolders.TryDelete(work); }
            #pragma warning restore CA1416
        }

        /// <summary>The records of the valid chunks, by the first and the last id each one names; 0 when a chunk names a range it cannot hold (64 KiB, a record has at least 28 bytes).</summary>
        internal static long Announced(IEnumerable<EvtxChunkInfo> chunks)
        {
            long all = 0;
            foreach (var chunk in chunks.Where(c => c.Valid))
            {
                long records = chunk.LastRecordId == -1 ? 0 : chunk.LastRecordId - chunk.FirstRecordId + 1;      // -1: the chunk says that it has none
                if (records is < 0 or > 65536 / 28) return 0;
                all += records;
            }
            return all;
        }
    }

    /// <summary>The reader of Windows over a log file: a record becomes the event the pages, the rules and the exports use.</summary>
    [SupportedOSPlatform("windows")]
    internal sealed class WindowsLogReader(string path, EventDescriptions descriptions) : ILogReader<ParsedEvent>
    {
        private readonly EventLogReader _reader = new(path, PathType.FilePath);

        public void Seek(long position) => _reader.Seek(SeekOrigin.Begin, position);

        public string? ReadMark()
        {
            using var record = Next();
            return record is null ? null : Xml(record);
        }

        public ParsedEvent? Read()
        {
            using var record = Next();
            if (record is null) return null;

            // the number, never LevelDisplayName: Windows translates the name
            string level = "";
            try { level = EventLevels.FromNumber(record.Level); } catch (EventLogException) { }

            string xml = Xml(record);
            var ev = new ParsedEvent
            {
                EventId = (int)record.Id,
                TimeCreated = record.TimeCreated ?? default, // missing time stays missing (never "now")
                ProviderName = record.ProviderName ?? "Windows",
                Level = level,
                MachineName = record.MachineName ?? "Local",
                Message = descriptions.For(record.ProviderName, record.Id, record.Version, record.Qualifiers, xml, () => Description(record), () => HasTexts(record)),
                XmlData = xml
            };

            var assessment = ForensicEventKnowledgeService.GetAssessment(ev);
            ev.OfficialDescription = assessment.ThreatScenarioRo;
            ev.TacticalExample = assessment.ContainmentPlaybookRo;
            ev.PotentialCriticality = assessment.MitreTtpRo;
            return ev;
        }

        public void Dispose() => _reader.Dispose();

        private EventRecord? Next()
        {
            try { return _reader.ReadEvent(); }
            catch (EventLogException ex) { throw new UnreadableRecordException(ex); }
        }

        private static string Xml(EventRecord record)
        {
            try { return record.ToXml() ?? string.Empty; } catch (Exception ex) when (ex is not OutOfMemoryException) { return string.Empty; }
        }

        /// <summary>
        /// Which answers of Windows mean „not installed” (read in System.Diagnostics.EventLog 10.0.10). FormatDescription returns null, without an exception of its own, when the texts of the
        /// provider cannot be opened (ERROR_EVT_PUBLISHER_METADATA_NOT_FOUND, _CHANNEL_NOT_FOUND, ERROR_FILE_NOT_FOUND, _PATH_NOT_FOUND) and when they hold none for the event
        /// (ERROR_EVT_MESSAGE_NOT_FOUND, _ID_NOT_FOUND, _LOCALE_NOT_FOUND, ERROR_MUI_FILE_NOT_FOUND, ERROR_RESOURCE_TYPE_NOT_FOUND, _LANG_NOT_FOUND). EventLogNotFoundException carries the
        /// same codes, EventLogProviderDisabledException that the provider is being removed (ERROR_EVT_PUBLISHER_DISABLED). Everything else (no rights, damaged data, a call that was cut off)
        /// can be otherwise at the next record: it is not kept.
        /// </summary>
        private static (string? Text, bool NotInstalled) Description(EventRecord record)
        {
            try { return record.FormatDescription() is { } text ? (text, false) : (null, true); }
            catch (Exception ex) when (ex is EventLogNotFoundException or EventLogProviderDisabledException) { return (null, true); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return (null, false); }
        }

        /// <summary>The name of the task is looked up through the same texts of the provider (those kept beside the log, then those of this station), and says it when they cannot be opened.</summary>
        private static bool HasTexts(EventRecord record)
        {
            try { _ = record.TaskDisplayName; return true; }
            catch (Exception ex) when (ex is EventLogNotFoundException or EventLogProviderDisabledException) { return false; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return true; }
        }
    }
}
