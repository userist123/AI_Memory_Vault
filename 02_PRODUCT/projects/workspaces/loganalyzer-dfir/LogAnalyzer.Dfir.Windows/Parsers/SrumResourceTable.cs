using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Windows.Native;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Reads the SRUM table „Application Resource Usage” into <see cref="SrumResourceUse"/>, record by record: nothing is kept of a record but its share of the sums. The table or a column that is missing, and an
/// error of the database in the middle of it, are told in <see cref="SrumResourceUse.Error"/> and never stop the reading of the other tables.
/// </summary>
internal static class SrumResourceTable
{
    public static void Read(EseReadOnlyDatabase db, IReadOnlyDictionary<int, string> names, SrumResourceUse into, CancellationToken ct)
    {
        into.Names = names;
        try
        {
            using var t = db.OpenTable(SrumResourceUse.Table);
            uint cTs = t.Column("TimeStamp"), cApp = t.Column("AppId"), cUser = t.Column("UserId"), cFgCycles = t.Column("ForegroundCycleTime"), cBgCycles = t.Column("BackgroundCycleTime"),
                 cFgRead = t.Column("ForegroundBytesRead"), cFgWritten = t.Column("ForegroundBytesWritten"), cBgRead = t.Column("BackgroundBytesRead"), cBgWritten = t.Column("BackgroundBytesWritten");
            foreach (var r in t.Rows())
            {
                ct.ThrowIfCancellationRequested();
                into.Add(new SrumResourceUse.Hour(r.Double(cTs), r.Int32(cApp), r.Int32(cUser), r.Int64(cFgCycles), r.Int64(cBgCycles),
                    r.Int64(cFgRead), r.Int64(cFgWritten), r.Int64(cBgRead), r.Int64(cBgWritten)));
            }
        }
        catch (InvalidOperationException ex) { into.Error = SrumNetworkParser.IsTableMissing(ex) ? "nu există în această bază (JET -1305)" : LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.'); }
    }
}
