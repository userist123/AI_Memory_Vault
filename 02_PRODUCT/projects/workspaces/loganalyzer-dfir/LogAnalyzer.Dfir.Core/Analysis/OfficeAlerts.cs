using System.Net;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>What one message of Office says.</summary>
/// <param name="Program">„Microsoft Word”, when the message names it.</param>
/// <param name="Text">The text, cleaned and cut.</param>
/// <param name="Document">The document that the text names, "" when it names none; it begins with „…” when the text does not show where the name begins.</param>
public sealed record OfficeAlert(string Program, string Text, string Document);

/// <summary>
/// The log of the Office messages (channel OAlerts, event 300, provider „Microsoft Office 16 Alerts”): the questions and warnings of Office, such as „Want to save your changes to 'Raport.docx'?”, name
/// documents that may no longer exist. The record has a few strings without names, whose meaning is not published (DLEAPP, windowsOfficeAlerts): the longest one is taken as the text. It shows
/// that the message was written to the log, not that somebody saw it or what the answer was, and it names no account. The text comes from evidence: it is limited and cleaned, and nothing it names is opened.
/// </summary>
public static class OfficeAlerts
{
    public const string Channel = "OAlerts", EventSource = "EventLog:" + Channel;
    public const int Id = 300;
    private const int MaxStrings = 12, MaxText = 4_000, MaxShown = 300, MaxName = 260;

    private const string Types = @"docx?|docm|dotx?|dotm|rtf|odt|xlsx?|xlsm|xlsb|xltx?|csv|ods|pptx?|pptm|ppsx?|potx?|odp|pdf|txt|xml|html?|mht|msg|eml|pst|ost|ics|vcf|one|pub|vsdx?|mpp|accdb|accde|mdb|zip|jpe?g|png|gif|tiff?";
    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    /// <summary>Between quotation marks, of any language: the whole name.</summary>
    private static readonly Regex Quoted = new(@"(?<![\p{L}\p{N}])[„“”«»""‘’‚'](?<n>[^„“”«»""‘’‚'<>|*?]{1,400}\.(?:" + Types + @"))[„“”«»""‘’‚']", How, RegexDefaults.RuleMatchTimeout);
    /// <summary>A path from the root, a share or an address: its beginning is known.</summary>
    private static readonly Regex FromRoot = new(@"(?<![\p{L}\p{N}])(?<n>(?:[A-Z]:\\|\\\\|https?://)[^„“”«»""<>|*?\r\n]{1,400}?\.(?:" + Types + @"))(?![\p{L}\p{N}])", How, RegexDefaults.RuleMatchTimeout);
    /// <summary>Neither: the last word of the name, for a name can have spaces in it.</summary>
    private static readonly Regex Word = new(@"(?<![^\s„“”«»""(])(?<n>[^\s\\/:*?""<>|„“”«»]{1,200}\.(?:" + Types + @"))(?![\p{L}\p{N}])", How, RegexDefaults.RuleMatchTimeout);

    /// <param name="strings">The strings of the event, in their order.</param>
    private static OfficeAlert? Of(string provider, int id, IEnumerable<string> strings)
    {
        if (id != Id || !provider.StartsWith("Microsoft Office", StringComparison.OrdinalIgnoreCase) || !provider.EndsWith("Alerts", StringComparison.OrdinalIgnoreCase)) return null;
        var all = strings.Take(MaxStrings).Where(s => s.Length > 0).Select(s => s.Length > MaxText ? s[..MaxText] : s).ToList();
        if (all.Count == 0) return null;
        var program = all.Count > 1 && all[0].Trim() is { Length: <= 60 } first && first.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) ? all[0] : "";
        var text = all.Skip(program.Length > 0 ? 1 : 0).MaxBy(s => s.Count(c => c == ' ')) ?? "";
        return new(RemoteToolLogText.Sane(program, 60), RemoteToolLogText.Sane(text, MaxShown), DocumentOf(text));
    }

    /// <summary>From the fields of the parser, where a string without a name is „Data0”, „Data1”…; null for any other event.</summary>
    public static OfficeAlert? Read(string provider, int id, IReadOnlyDictionary<string, string> fields) => Of(provider, id, Enumerable.Range(0, MaxStrings).Select(i => fields.GetValueOrDefault($"Data{i}") ?? ""));

    /// <summary>From the XML of the event; null for any other event.</summary>
    public static OfficeAlert? Read(string provider, int id, string? xml) => id != Id || xml is null ? null
        : Of(provider, id, DataElement.Matches(xml.Length > 500_000 ? xml[..500_000] : xml).Take(MaxStrings).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));

    private static readonly Regex DataElement = new("<Data>([^<]*)</Data>", RegexOptions.CultureInvariant, RegexDefaults.RuleMatchTimeout);

    private static string DocumentOf(string text)
    {
        try
        {
            string name = "";
            if (Quoted.Match(text) is { Success: true } q) name = q.Groups["n"].Value;
            else if (FromRoot.Match(text) is { Success: true } r) name = r.Groups["n"].Value;
            else if (Word.Match(text) is { Success: true } w) name = "… " + w.Groups["n"].Value;
            name = RemoteToolLogText.Sane(name, MaxName);
            // the template of Word itself, about which Word asks at closing, is nobody's document
            return name.EndsWith("Normal.dotm", StringComparison.OrdinalIgnoreCase) || name.EndsWith("NormalEmail.dotm", StringComparison.OrdinalIgnoreCase) ? "" : name;
        }
        catch (RegexMatchTimeoutException) { return ""; }
    }

    /// <summary>The words of the row and of the details.</summary>
    public static string Sentence(OfficeAlert a) =>
        $"{(a.Program.Length > 0 ? a.Program : "Office")} a scris în jurnalul de mesaje: „{a.Text}”. Arată că mesajul a fost scris în jurnal, nu că l-a văzut cineva sau ce s-a răspuns; contul nu este în înregistrare.";
}
