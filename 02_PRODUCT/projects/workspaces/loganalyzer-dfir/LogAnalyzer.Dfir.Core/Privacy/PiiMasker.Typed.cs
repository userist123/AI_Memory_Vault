using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// What the sentences about the own actions of an account hold and no pattern of an identifier finds: the name of a share, the name somebody gave to a saved session or to a stick (the label of a
/// volume), a text typed where an address belongs, the words searched for in File Explorer. They are hidden whole. They are found by the sentence, which the case keeps, so a reopened case hides the
/// same, and only there: a label like „DATE” or „USB” changes no other word of the report. A serial is told by its place too, whatever it looks like.
/// </summary>
public sealed partial class PiiMasker
{
    /// <summary>Printed in place of a text that a person typed or chose.</summary>
    public const string TypedHidden = "[ascuns]";

    // the fields that repeat such a text whole
    private static readonly HashSet<string> TypedFields = new(StringComparer.OrdinalIgnoreCase) { "RemoteAddress", "SavedSession", "SearchedText", "VolumeLabel" };

    private static readonly string[] TypedSigns = [" de rețea", ", sesiunea „", @"\Sessions\", ConnectionsFromHere.NotAnAddress, "Text căutat în File Explorer", @"\EMDMgmt\", "RemoteAddress=", "SavedSession=", "SearchedText=",
        "eticheta „", ", după serie: „", "numele discului: „", "volumul NTFS „", "VolumeLabel=", @"\Network\", @"\Terminal Server Client\Servers\", @"\SshHostKeys", @"\MountPoints2\##"];
    // a line of evidence of the report: „EV-000001 · the place · Citat: „…””
    private const string Quoted = @" · (?:Citat|Valoare potrivită): „", InPlace = "(?:(?!" + Quoted + @")[^\r\n])", PlaceEnds = Quoted + @"|#deleted|[\r\n]|$";
    private static readonly Regex TypedText = Make(
        // the server stays for the patterns of the names, what follows it does not
        @"(?<pre>(?:unitatea de rețea [^„\r\n]{1,24} spre|” spre(?<=unitatea de rețea „[^”\r\n]{1,300}” spre)|unităților de rețea:) „(?:\\\\[^\\”\r\n]{1,260}\\|[A-Za-z]{2,8}://[^/”\r\n]{1,260}/))[^”\r\n]+" +
        @"|(?<pre>Adresă salvată în (?:PuTTY|WinSCP), sesiunea „)[^”\r\n]+" +
        @"|(?<pre>Text căutat în File Explorer, păstrat [^\r\n]{1,300}?: „)[^”\r\n]+" +
        @"|(?<pre>\\(?:PuTTY|WinSCP 2)\\Sessions\\)[^\\\r\n]+?(?=\\|" + PlaceEnds + ")" +
        // the name of the key of a drive is its letter; another one was chosen by somebody
        @"|(?<pre>unitatea de rețea „)[^”\r\n]+(?=” spre „)" +
        @"|(?<pre>NTUSER\\Network\\)(?![A-Za-z](?:[\\\s#]|$))[^\r\n]+?(?=\\RemotePath|" + PlaceEnds + ")" +
        @"|(?<pre>\\MountPoints2\\##)[^\r\n]+?(?=" + PlaceEnds + ")" +
        // the same names in the command of a manual check, „reg query "HKCU\Network\…" /v RemotePath”, where they end at the quotation mark
        @"|(?<pre>reg query ""(?:(?:HKCU|HKLM\\LA_VERIFY)\\Network\\(?![A-Za-z]"")|[^""\r\n]{1,300}?\\(?:MountPoints2\\##|(?:PuTTY|WinSCP 2)\\Sessions\\|Terminal Server Client\\Servers\\(?!" + Address + @"""))))[^""\r\n]+" +
        @"|(?<pre>\\SshHostKeys"" /v ""[^""@\r\n]{1,64}@[0-9]{1,5}:)(?!" + Address + @""")[^""\r\n]+" +
        // a text that is no address is hidden in the sentence, so it is in the key that held it
        @"|(?<pre>\\Terminal Server Client\\Servers\\|\\SshHostKeys\\[^\\@\r\n]{1,64}@[0-9]{1,5}:)(?!" + Address + @"(?:[\\""]|" + PlaceEnds + @"))[^\\\r\n]+?(?=\\|" + PlaceEnds + ")" +
        // the label of a volume: NtfsVolumeLog and VolumeLabels write no closing quote inside it
        @"|(?<pre>(?<![\p{L}\p{N}])eticheta „)[^”\r\n]+" +
        @"|(?<pre>(?:, după serie|numele discului): „)[^”\r\n]+" +
        @"|(?<pre>\(seria volumului [^()\r\n]{1,60}\), „)[^”\r\n]+" +
        @"|(?<pre>volumul NTFS „)(?:[^\r\n]{1,64}?(?=”, seria )|[^”\r\n]+)" +
        // the same in the quote of a row, „SearchedText=…; ValueName=0”: the text may hold „; ” itself, so nothing after it is trusted to be another field
        @"|(?<pre>(?<![\p{L}\p{N}_])(?:RemoteAddress|SavedSession|SearchedText|VolumeLabel)=)[^\r\n]+" +
        // the name of the key joins the disk, its interface, the label and the serial of the volume as a decimal number: „…#{guid}ARHIVA_123456”. Without the interface the label begins nobody knows where
        @"|(?<pre>\\EMDMgmt\\" + InPlace + @"{1,1500}?#\{[0-9A-Fa-f-]{36}\})(?!\[ascuns\])(?:" + InPlace + "{0,128}" + VolumeNumber + @"|[^\r\n]+?(?=" + PlaceEnds + "))" +
        @"|(?<pre>\\EMDMgmt\\)(?!\[ascuns\]|" + InPlace + @"{1,1500}?#\{[0-9A-Fa-f-]{36}\})(?:" + InPlace + "{0,1024}" + VolumeNumber + @"|[^\r\n]+?(?=" + PlaceEnds + "))" +
        @"|(?<pre>„)[^„”\r\n]+(?=”" + Regex.Escape(ConnectionsFromHere.NotAnAddress) + ")");
    // „srv01:3390”, „[2001:db8::1]”: what ConnectionsFromHere takes for a computer
    private const string Address = @"(?:\[[0-9A-Fa-f:.]{2,45}\](?::[0-9]{1,5})?|(?=[^\\\r\n]*[\p{L}.:])[\p{L}\p{N}][\p{L}\p{N}._:-]*)";
    private const string VolumeNumber = @"_[0-9]{1,10}(?=$|[\\\s”);,#""'])";
    private static readonly Regex RemoteUser = Make(@", cu numele de utilizator „(?<u>[^”\r\n]{1,400})”");

    private static string HideTyped(string s) => TypedSigns.Any(sign => s.Contains(sign, StringComparison.Ordinal)) ? TypedText.Replace(s, m => m.Groups["pre"].Value + TypedHidden) : s;

    // ---- serials told by their place ----

    private static readonly string[] SerialPlaceSigns = ["cod de produs ", "(EMDMgmt)", "seria volumului ", "USB ", " pe disc ", ", pe discul „", ", pe un disc cu ", "Serial=", "SerialNumber="];

    /// <summary>Where a sentence of the analysis, or the quote of a row, gives the serial of one device: there it is hidden whatever it looks like, also „7Q1” or a serial of letters only.</summary>
    private static readonly Regex SerialPlace = Make(
        @"(?<pre>cod de produs [0-9A-F]{4}, seria „)(?<s>[^”\r\n]{1,200})(?=”)" +
        @"|(?<pre>este al dispozitivului USB cu seria )(?<s>[^\r\n]{1,200}?)(?= \(EMDMgmt\))" +
        @"|(?<pre>seria volumului )(?<s>[0-9A-F]{8})(?![\p{L}\p{N}])" +
        @"|(?<pre>^USB [^\r\n]{0,300}\()(?<s>[^()\r\n]{1,200})(?=\): )" +
        @"|(?<pre>Volumul \S{1,80} pe disc )(?<s>[^()\r\n]{1,200}?)(?= \(MountedDevices\))" +
        @"|(?<pre>, pe (?:discul „[^”\r\n]{1,200}”, |un disc cu )seria )(?<s>[^,;\r\n]{1,128}?)(?=[,;]|\.?$)" +
        @"|(?<pre>(?<![\p{L}\p{N}_])[A-Za-z]{0,24}Serial(?:Number)?=)(?<s>[^;,”…\r\n]{1,200})(?=[;,”]|[\r\n]|$)");

    /// <summary>The serials that no text can be searched for (without a digit, or under four characters, they are also words): hidden only after a word that announces a serial.</summary>
    private readonly HashSet<string> _announcedSerials = new(StringComparer.Ordinal);
    private static readonly Regex AnnouncedSerial = Make(@"(?<pre>(?<![\p{L}\p{N}])(?i:(?<spoken>seri[ae])|mediul?(?:ui)?|suport(?:ul(?:ui)?)?|amovibil) [„""(]?)(?<s>[^\s„”""(),;:]{2,200})");

    /// <summary>What a manufacturer or Windows writes where there is no serial: it names no device.</summary>
    private static bool IsNoSerial(string s) => s.All(c => c == '0' || !char.IsLetterOrDigit(c)) || s.ToUpperInvariant() is "NULL" or "N/A" or "NA" or "NONE" or "UNKNOWN";

    private void KnownByPlace(string serial)
    {
        if (serial.Length < 2 || serial.Length >= 4 && serial.Any(char.IsDigit) || IsNoSerial(serial) || IsIssued(serial)) return;
        _announcedSerials.Add(serial);
        _announcedSerials.Add(serial.ToUpperInvariant());   // the findings write it so
    }

    private static IEnumerable<Match> SerialPlacesIn(string s) => SerialPlaceSigns.Any(sign => s.Contains(sign, StringComparison.Ordinal)) ? SerialPlace.Matches(s) : [];

    private string MaskSerialPlaces(string s)
    {
        if (SerialPlaceSigns.Any(sign => s.Contains(sign, StringComparison.Ordinal)))
            s = SerialPlace.Replace(s, m => m.Groups["s"].Value is var v && (IsNoSerial(v) || IsIssued(v.Trim())) ? m.Value : m.Groups["pre"].Value + MaskSerial(v));
        return _announcedSerials.Count == 0 ? s : AnnouncedSerial.Replace(s, m =>
        {
            var written = m.Groups["s"].Value;
            var serial = PortSuffix.Replace(written.TrimEnd('.'), "");
            return !_announcedSerials.Contains(serial) || !m.Groups["spoken"].Success && serial.Length < 6 ? m.Value : m.Groups["pre"].Value + Pseudo(_serials, serial, "Serial") + written[serial.Length..];
        });
    }

    /// <summary>The computer and the name used there, from a row about a connection started on the station: both are in what the case keeps.</summary>
    private void LearnReached(TimelineEvent e)
    {
        if (e.Source != ConnectionsFromHere.EventSource) return;
        KnownHost(e.Dns);
        foreach (Match m in RemoteUser.Matches(e.Summary))
        {
            var name = m.Groups["u"].Value;
            KnownUser(name);
            if (name.IndexOf('@') is > 0 and var at) KnownUser(name[..at]);
        }
    }
}
