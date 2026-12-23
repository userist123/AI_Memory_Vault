using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// What the sentences about the own actions of an account hold and no pattern of an identifier finds: the name of a share, the name somebody gave to a saved session, a text typed where an
/// address belongs, the words searched for in File Explorer. They are hidden whole. They are found by the sentence, which the case keeps, so a reopened case hides the same.
/// </summary>
public sealed partial class PiiMasker
{
    /// <summary>Printed in place of a text that a person typed or chose.</summary>
    public const string TypedHidden = "[ascuns]";

    // the fields that repeat such a text whole
    private static readonly HashSet<string> TypedFields = new(StringComparer.OrdinalIgnoreCase) { "RemoteAddress", "SavedSession", "SearchedText" };

    private static readonly string[] TypedSigns = [" de rețea", ", sesiunea „", @"\Sessions\", ConnectionsFromHere.NotAnAddress, "Text căutat în File Explorer", @"\EMDMgmt\", "RemoteAddress=", "SavedSession=", "SearchedText="];
    private static readonly Regex TypedText = Make(
        // the server stays for the patterns of the names, what follows it does not
        @"(?<pre>(?:unitatea de rețea [^„\r\n]{1,24} spre|unităților de rețea:) „(?:\\\\[^\\”\r\n]{1,260}\\|[A-Za-z]{2,8}://[^/”\r\n]{1,260}/))[^”\r\n]+" +
        @"|(?<pre>Adresă salvată în (?:PuTTY|WinSCP), sesiunea „)[^”\r\n]+" +
        @"|(?<pre>Text căutat în File Explorer, păstrat [^\r\n]{1,300}?: „)[^”\r\n]+" +
        @"|(?<pre>\\(?:PuTTY|WinSCP 2)\\Sessions\\)[^\\\r\n]+" +
        // the same in the quote of a row, „SearchedText=…; ValueName=0”: the text may hold „; ” itself, so nothing after it is trusted to be another field
        @"|(?<pre>(?<![\p{L}\p{N}_])(?:RemoteAddress|SavedSession|SearchedText)=)[^\r\n]+" +
        // the serial of the volume, written there as a decimal number
        @"|(?<pre>\\EMDMgmt\\[^\r\n]{0,2000}_)[0-9]{1,10}(?=$|[\\\s”);,])" +
        @"|(?<pre>„)[^„”\r\n]+(?=”" + Regex.Escape(ConnectionsFromHere.NotAnAddress) + ")");
    private static readonly Regex RemoteUser = Make(@", cu numele de utilizator „(?<u>[^”\r\n]{1,400})”");

    private static string HideTyped(string s) => TypedSigns.Any(sign => s.Contains(sign, StringComparison.Ordinal)) ? TypedText.Replace(s, m => m.Groups["pre"].Value + TypedHidden) : s;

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
