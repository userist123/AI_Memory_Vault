using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// Hides the passwords in a command line or a script before it is shown on a screen or written in an output, and nothing else: addresses, paths, switches and the commands
/// chained after the password stay readable. The evidence, the timeline of the case, the hashes and the rules keep the original text: a rule never reads masked text.
/// <para>The forms of a script are regular expressions with bounded or non-overlapping repetitions and a time limit; a command line is read word by word
/// (<see cref="SecretWords"/>), so that what a word means is decided by the program of its command. Both take a time proportional to the text, which is written by whoever ran
/// the command. A text that could not be checked in time is not shown at all.</para>
/// </summary>
public static partial class SecretMask
{
    public const string Hidden = "•••";
    /// <summary>Said once in every document that shows commands. True for a case and for a session of live logs that has no case: it names the evidence, not the case.</summary>
    public const string Notice = "Parolele scrise în comenzi nu se arată: în locul lor apare „•••”. Textul original rămâne neschimbat în probe (jurnalele și fișierele din care provine).";
    public const string NotChecked = "(text neafișat: nu s-a putut verifica la timp dacă conține o parolă; textul original este în jurnalul din care provine)";

    /// <summary>A text in quotation marks, also escaped („\"x\"”) or doubled („""x""”) inside another one; never an empty one, which hides nothing.</summary>
    private const string Quoted = @"(?:""""(?=[^\s""])[^""\r\n]*""""|[\\`]?""[^""]+""|''(?=[^\s'])[^'\r\n]*''|[\\`]?'[^']+'|[“„][^“”„]+”|‘[^‘’]+’)";
    private const string Word = "(?:password|passwd|passphrase|pwd|parola)";

    internal static Regex Make(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(3));

    /// <summary>The group „v” is the password.</summary>
    private static readonly Regex[] Forms =
    [
        Make(@"://[^/\s:@""'<>]{0,256}:(?<v>[^/\s?#""'<>”]{1,512})@"),                                                                           // https://name:password@…
        Make(@";[ \t]{0,8}(?:password|pwd)[ \t]{0,8}=[ \t]{0,8}(?<v>" + Quoted + @"|(?![$(•""'\s])[^;""'\r\n]+)"),                               // a connection string: the value can have spaces
        Make(@"\$[\w.:]{0,60}?" + Word + @"\w{0,30}\s{0,8}=\s{0,8}(?<v>" + Quoted + ")"),                                                        // $password = '…', $c.Password = "…"
        Make(@"ConvertTo-SecureString\s{1,8}(?:-(?:As\w{0,12}|F\w{0,5}|S\w{0,5})[:\s]\s{0,8}){0,4}(?<v>" + Quoted + @"|(?![-$(@\s'""“„•\\`])[^\s;|&)}'""”]+)"),
        Make(@"(?<v>'[^'\r\n]+'|""[^""\r\n]+"")\s{0,8}\|\s{0,8}ConvertTo-SecureString\b"),
        // NetworkCredential('name','password'), [PSCredential]::new("name", …), -ArgumentList 'name','password'
        Make(@"\b(?:Network|PS)Credential\b[\]\\`""']{0,3}\s{0,8}(?:::\s{0,8}new\s{0,8})?(?:-\w{1,20}[:\s]\s{0,8})?[(@]{0,3}\s{0,8}(?:" + Quoted + @"|[^\s,()'""]{1,200})\s{0,8},\s{0,8}(?<v>" + Quoted + ")"),
        // "password":"…" of JSON, also with \" inside a command; password:"…"
        Make(@"(?<q>\\?[""'])[\w.-]{0,40}" + Word + @"\k<q>\s{0,8}:\s{0,8}(?:\\""(?<v>[^""\\\r\n]+)\\""|""(?<v>(?:[^""\\\r\n]|\\.)+)""|'(?<v>[^'\r\n]+)'|(?<v>\d{3,}))"),
        Make(@"(?<![\w""'\\$/-])" + Word + @"\s{0,8}:\s{0,8}(?<v>" + Quoted + ")"),
        Make(@"\bAuthorization\b[\\`]?[""']?\s{0,8}[:=]\s{0,8}[\\`]?[""']?(?:Basic|Bearer|Token|NTLM|Negotiate)\s{1,8}(?<v>[A-Za-z0-9+/=._~-]{6,})"),
        Make(@"<(?:\w{1,20}:)?\w{0,40}Password\b[^<>\r\n]{0,80}>(?<v>[^<\r\n]{1,256})</"),
    ];

    // password=…, PGPASSWORD=…, "DefaultPassword"="…"; what stands before it is looked at in Assignments
    private static readonly Regex Assignment = Make(Word + @"[\\`]?[""']?[ \t]{0,8}=(?!=)[ \t]{0,8}(?<v>" + Quoted + @"|(?![$(•@]|Read-Host\b|Get-Credential\b)[^\s;&|<>""'”]+)");
    private static readonly Regex Flag = Make(@"^(?:\d|true|false|yes|no|on|off|da|nu|null|none|enabled|disabled)$");

    // „$p = '…'” is a password only next to something that takes one
    private static readonly Regex CredentialNearby = Make(@"SecureString|Credential|-Password\b|\bnet1?(?:\.exe)?\s{1,8}use\b");
    private static readonly Regex UsedAsSecret = Make(@"(?:ConvertTo-SecureString\s{1,8}(?:-\w{1,20}\s{1,8}){0,4}|(?:PSCredential|NetworkCredential)[^\r\n$]{0,80}(?:\$\w{1,40}\s{0,8})?,\s{0,8})\$(?<n>\w{1,40})");
    private static readonly Regex Assigned = Make(@"\$(?<n>\w{1,40})\s{0,8}=\s{0,8}(?<v>" + Quoted + ")");
    private static readonly string[] SecretVariables = ["p", "pw", "pass", "secret", "sec", "pp", "cred"];

    private static readonly Regex PathOrAddress = Make(@"^[\\`]?[""'“„]{0,2}(?:[a-z][a-z0-9+.-]{1,20}://|\\\\[\w.-]+\\|[a-z]:\\|\.{1,2}\\|%\w{1,40}%(?:$|\\))");

    /// <summary>A path or an address is what a command works with, not its password.</summary>
    internal static bool IsPathOrAddress(string value) => PathOrAddress.IsMatch(value);
    internal static bool IsFlag(string value) => Flag.IsMatch(value);

    private static readonly SearchValues<char> MayHoldSecret = SearchValues.Create(":=| \t\r\n");

    public static string Apply(string? text)
    {
        // every form needs a space, „:”, „=” or „|”: a name alone is not searched (this runs for every live alert)
        if (string.IsNullOrEmpty(text) || !text.AsSpan().ContainsAny(MayHoldSecret) && !text.Any(char.IsWhiteSpace)) return text ?? "";
        try { return Render(text, Find(text, 0)); }
        catch (RegexMatchTimeoutException) { return NotChecked; }
    }

    /// <summary>True when a password was hidden in one of the texts: the document then says <see cref="Notice"/>.</summary>
    public static bool AnyHidden(IEnumerable<string?> texts) => texts.Any(t => t is not null && t.Contains(Hidden, StringComparison.Ordinal));

    /// <summary>Where the passwords of a text stand.</summary>
    internal static List<(int Start, int End)> Find(string text, int depth)
    {
        var hide = new List<(int Start, int End)>();
        void Add(Group v)
        {
            if (IsPathOrAddress(v.Value)) return;
            int end = v.Index + v.Length;
            if (SecretWords.IsQuote(text[end - 1])) hide.Add((v.Index, end));
            else if (SecretWords.HidePieces(text, v.Index, end, hide) == end) SecretWords.Rest(text, end, text.Length, inBlock: true, hide);
        }
        foreach (var form in Forms)
            foreach (Match m in form.Matches(text)) Add(m.Groups["v"]);
        int read = 0;
        foreach (Match m in Assignment.Matches(text))
            if (m.Index >= read) read = Assign(text, m, Add);
        if (CredentialNearby.IsMatch(text))
        {
            var names = new HashSet<string>(SecretVariables, StringComparer.OrdinalIgnoreCase);
            foreach (Match used in UsedAsSecret.Matches(text)) names.Add(used.Groups["n"].Value);
            foreach (Match m in Assigned.Matches(text)) if (names.Contains(m.Groups["n"].Value)) Add(m.Groups["v"]);
        }
        new SecretWords(text, hide, depth).Read(0, text.Length);
        return hide;
    }

    /// <summary>Returns where the value ends: what stands inside it is not read again.</summary>
    private static int Assign(string text, Match m, Action<Group> add)
    {
        int name = m.Index;
        while (name > 0 && m.Index - name < 64 && (char.IsLetterOrDigit(text[name - 1]) || text[name - 1] is '_' or '-' or '.')) name--;
        if (text[name] == '-') return m.Index;                                          // an option: read with its command
        var v = m.Groups["v"];
        bool quoted = SecretWords.IsQuote(v.Value[0]) || v.Length > 1 && v.Value[0] is '\\' or '`' && SecretWords.IsQuote(v.Value[1]);
        int scope = name;
        if (scope > 0 && text[scope - 1] == ':') { scope--; while (scope > 0 && name - scope < 20 && char.IsAsciiLetter(text[scope - 1])) scope--; }   // $env:PGPASSWORD
        if (scope > 0 && text[scope - 1] == '$' && !quoted) return m.Index;             // $password = Get-Content …
        if (name < m.Index && IsFlag(v.Value.Trim('"', '\''))) return m.Index;          // PromptForPassword=1 is a setting
        // „set NAME=a value” keeps the spaces, up to the end of the command
        int before = name; if (before > 0 && text[before - 1] == '"') before--;
        if (!quoted && before >= 4 && text[before - 1] is ' ' or '\t' && string.Compare(text, before - 4, "set", 0, 3, StringComparison.OrdinalIgnoreCase) == 0
            && (before == 4 || !char.IsLetterOrDigit(text[before - 5])))
        {
            int end = v.Index + v.Length;
            while (end < text.Length && text[end] is not ('\r' or '\n' or '"' or '&' or '|' or '<' or '>')) end++;
            var whole = LongerValue.Match(text, v.Index, end - v.Index);
            if (whole.Success) { add(whole); return end; }
        }
        add(v);
        return m.Index;
    }
    private static readonly Regex LongerValue = new(@"\S(?:.*\S)?", RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(3));

    private static string Render(string text, List<(int Start, int End)> hide)
    {
        if (hide.Count == 0) return text;
        var shown = new StringBuilder(text.Length);
        int at = 0, covered = -1;
        foreach (var (start, end) in hide.OrderBy(h => h.Start))
        {
            if (start > covered) shown.Append(text, at, start - at).Append(Hidden);
            else if (end <= covered) continue;
            at = covered = end;
        }
        return shown.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// The text behind a PowerShell „-EncodedCommand”: Base64 of UTF-16, up to the first character that is not Base64 (a quote can be cut). Null when it is not a readable text.
    /// </summary>
    internal static string? Decoded(string value)
    {
        int n = 0;
        while (n < value.Length && (char.IsAsciiLetterOrDigit(value[n]) || value[n] is '+' or '/')) n++;
        if (n % 4 == 1) n--;
        if (n < 8) return null;
        var bytes = Convert.FromBase64String(value[..n].PadRight((n + 3) / 4 * 4, '='));
        var text = Encoding.Unicode.GetString(bytes, 0, bytes.Length / 2 * 2);
        return text.Length >= 3 && text.Count(ch => ch is '\t' or '\r' or '\n' || ch is >= ' ' and < '\u0250' || ch is >= '\u2010' and <= '\u2026') >= text.Length * 0.9 ? text : null;
    }
}
