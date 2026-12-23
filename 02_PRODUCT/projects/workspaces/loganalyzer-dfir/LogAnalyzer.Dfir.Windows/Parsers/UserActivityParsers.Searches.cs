using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// What was typed in the search box of File Explorer: WordWheelQuery keeps each text once (value „0”, „1”, …: UTF-16 ended by a zero) and their order in MRUListEx, the newest first.
/// The key is written with a search, so its time is that of the text the list names first and of no other. It says what was searched for, not what was found or opened.
/// </summary>
internal static partial class UserActivity
{
    internal const string SearchesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\WordWheelQuery";
    /// <summary>Most searches read from one hive; the rest are reported as a gap.</summary>
    internal const int MaxSearches = 2_000;
    private const int MaxSearchChars = 512;

    internal static void Searches(RawRegistry reg, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        if (reg.OpenKey(SearchesKey) is not { } key) return;
        const string source = UserActivityAnalysis.Searches;
        var account = UserHiveParser.OwnerOf(item);
        var (ordered, anomalies, _) = MruOrder(key);
        NoteAnomalies(result, source, key.Path, anomalies);
        var listed = ListedIndexes(key);
        var newest = key.Value("MRUListEx") is { Data.Length: >= 4 } list ? BinaryPrimitives.ReadUInt32LittleEndian(list.Data).ToString(CultureInfo.InvariantCulture) : "";
        int place = 0, unreadable = 0;
        foreach (var (name, value) in ordered.Take(MaxSearches))
        {
            ct.ThrowIfCancellationRequested();
            bool inList = listed.Contains(name), isNewest = inList && name == newest;
            if (inList) place++;
            var text = RemoteTools.ConnectionsFromHere.Shown(SearchText(value.Data), MaxSearchChars);
            if (text.Length == 0) { unreadable++; continue; }
            sink.Add(new TimelineEvent
            {
                Time = isNewest ? Hive.KeyTime(key) : Timestamp.Unknown(),
                TimeSemantics = isNewest ? $"{source}: key last written (time of the newest entry)" : $"{source}: no time of its own (only the newest entry has the key time)",
                Source = source, EvidenceId = item.EvidenceId, User = account,
                Summary = "Text căutat în File Explorer, păstrat " + (account.Length > 0 ? $"în profilul „{RemoteTools.ConnectionsFromHere.Shown(account, 128)}”" : "într-un registru de utilizator despre care nu se știe al cui este") +
                          (inList ? $" (poziția {place} în listă)" : " (fără loc în ordinea listei)") + $": „{text}”. Nu arată ce s-a găsit sau s-a deschis.",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
                Locator = $@"NTUSER\{SearchesKey}\{name}",
                Fields = { ["SearchedText"] = text, ["MruPosition"] = inList ? (place - 1).ToString(CultureInfo.InvariantCulture) : "", ["Account"] = account, ["ValueName"] = name, ["Key"] = SearchesKey },
            });
            result.Records++;
        }
        if (unreadable > 0)
        {
            result.MalformedRecords += unreadable;
            result.Gaps.Add(new EvidenceGap(source, EvidenceStatus.Partial, $"{RoText.Count(unreadable, "căutare", "căutări")} din Explorer nu {(unreadable == 1 ? "a putut fi citită" : "au putut fi citite")} (valoare goală sau fără text)",
                "Lipsesc texte căutate din acest profil", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (ordered.Count > MaxSearches)
            result.Gaps.Add(new EvidenceGap(source, EvidenceStatus.Partial, $"peste {RoText.Number(MaxSearches)} de căutări în Explorer; restul nu au fost citite",
                "Căutările de după limită lipsesc din cronologie", "Citirea cheii din registrul copiat, cu altă unealtă", "Posibil"));
    }

    /// <summary>The UTF-16 text up to its zero; no more than one character over the limit is decoded, so a value of 1 MB costs as much as a short one.</summary>
    private static string SearchText(byte[] data)
    {
        var s = Encoding.Unicode.GetString(data, 0, Math.Min(data.Length & ~1, (MaxSearchChars + 1) * 2));
        return s.IndexOf('\0') is >= 0 and var end ? s[..end] : s;
    }
}
