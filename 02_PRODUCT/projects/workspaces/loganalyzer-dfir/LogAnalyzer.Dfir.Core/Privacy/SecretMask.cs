using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// Hides the passwords in a command line or a script before it is shown on a screen or written in an output, and nothing else: addresses, paths, switches and the commands
/// chained after the password stay readable. The evidence, the timeline of the case, the hashes and the rules keep the original text: a rule never reads masked text.
/// <para>The forms of a script are regular expressions with bounded or non-overlapping repetitions and a time limit; a command line is read word by word
/// (<see cref="SecretWords"/>), so that what a word means is decided by the program of its command. Both take a time proportional to the text, which is written by whoever ran
/// the command. A text that could not be checked in time is not shown: only its program is, and the reason.</para>
/// </summary>
public static partial class SecretMask
{
    public const string Hidden = "•••";
    /// <summary>
    /// Said once in every document that shows commands. True for a case and for a session of live logs that has no case: it names the evidence, not the case. It promises no more than what is
    /// done: a password can be written in a way that is not known here.
    /// </summary>
    public const string Notice = "Parolele recunoscute în comenzi se ascund; una scrisă altfel poate rămâne vizibilă. În locul unei parole ascunse apare „•••”; textul original rămâne neschimbat în probe (jurnalele și fișierele din care provine).";
    public const string NotChecked = "(text neafișat: nu s-a putut verifica la timp dacă conține o parolă; textul original este în jurnalul din care provine)";

    /// <summary>
    /// A text in quotation marks, also escaped („\"x\"”) or doubled („""x""”) inside another one; never an empty one, which hides nothing. „…” and the end of the text close it too: a command
    /// that was cut before it came here lost its mark, not its password.
    /// </summary>
    private static readonly string Quoted = @"(?:""""(?=[^\s""])[^""\r\n]*""""|''(?=[^\s'])[^'\r\n]*''|" + Closed(@"[\\`]?""", "\"", "\"") + "|" + Closed(@"[\\`]?'", "'", "'") + "|" + Closed("[“„]", "”", "“”„")
        + "|" + Closed("‘", "’", "‘’") + "|" + Cut(@"[\\`]?""", "\"") + "|" + Cut(@"[\\`]?'", "'") + "|" + Cut("[“„]", "“”„") + "|" + Cut("‘", "‘’") + ")";
    private static string Closed(string open, string close, string not) => $@"{open}(?>[^{not}…]+(?:…(?=\w)[^{not}…]+)*){close}";
    private static string Cut(string open, string not) => $@"{open}(?>[^{not}…\r\n]+)(?:…|$)";
    private const string Word = "(?:password|passwd|passphrase|pwd|parola)";

    /// <summary>
    /// For the programs that take the password by its place among the words. A sentence about such a program („autologon.exe a fost pornit din …”) gives no password: its words are not its
    /// arguments, and neither is an option, a file of the user („~/…”) or „-” (from the keyboard).
    /// </summary>
    private const string NotOfSentence = @"(?!(?:a|au|e|este|sunt|nu|s-a|din|pe|de|la|în|cu|și|si|sau|care|pentru|prin|ca|rulat|rulată|rulează|pornit|pornită|găsit|găsită|există|apare|was|is|has|ran|not|and|or|from|in|on|at|to|the|for)(?![\w.@-]))";
    private const string OneWord = NotOfSentence + @"(?:""[^""\r\n]{1,200}""|'[^'\r\n]{1,200}'|[^\s""'&|;<>]{1,200})", AfterName = @"(?:\.exe)?[\\`]?[""'”]?";
    private static readonly string ByPlace = "(?<v>" + Quoted + "|" + NotOfSentence + @"(?![-/~*•…])[^\s;&|<>""”]{0,512}[^\s;&|<>""'”])";

    internal static Regex Make(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(3));

    /// <summary>The group „v” is the password.</summary>
    private static readonly Regex[] Forms =
    [
        Make(@"://[^/\s:@""'<>]{0,256}:(?<v>[^/\s?#""'<>”]{1,512})@"),                                                                           // https://name:password@…
        Make(@"://(?!\[)[^/\s:@""'<>…]{1,256}:(?!\d{0,5}(?:…|$))(?<v>[^/\s?#""'<>”…@]{1,512})(?:…|$)"),                                         // the same, cut before its „@”
        Make(@";[ \t]{0,8}(?:password|pwd)[ \t]{0,8}=[ \t]{0,8}(?<v>" + Quoted + @"|(?![$(•""'\s])[^;""'\r\n]+)"),                               // a connection string: the value can have spaces
        Make(@"\$[\w.:]{0,60}?(?:" + Word + @"\w{0,30}|(?<!by|com|sur|tres)pass)\s{0,8}=\s{0,8}(?<v>" + Quoted + ")"),                          // $password = '…', $c.Password = "…", $adminPass = "…"
        Make(@"ConvertTo-SecureString\s{1,8}(?:-(?:As\w{0,12}|F\w{0,5}|S\w{0,5})[:\s]\s{0,8}){0,4}(?<v>" + Quoted + @"|(?![-$(@\s'""“„•\\`])[^\s;|&)}'""”]+)"),
        Make(@"(?<v>'[^'\r\n]+'|""[^""\r\n]+"")\s{0,8}\|\s{0,8}ConvertTo-SecureString\b"),
        // NetworkCredential('name','password'), [PSCredential]::new("name", …), -ArgumentList 'name','password'
        Make(@"\b(?:Network|PS)Credential\b[\]\\`""']{0,3}\s{0,8}(?:::\s{0,8}new\s{0,8})?(?:-\w{1,20}[:\s]\s{0,8})?[(@]{0,3}\s{0,8}(?:" + Quoted + @"|[^\s,()'""]{1,200})\s{0,8},\s{0,8}(?<v>" + Quoted + ")"),
        // "password":"…" of JSON, also with \" inside a command; password:"…"
        Make(@"(?<q>\\?[""'])[\w.-]{0,40}" + Word + @"\k<q>\s{0,8}:\s{0,8}(?:\\""(?<v>[^""\\\r\n]+)\\""|""(?<v>(?:[^""\\\r\n]|\\.)+)""|'(?<v>[^'\r\n]+)'|(?<v>\d{3,}))"),
        Make(@"(?<![\w""'\\$/-])" + Word + @"\s{0,8}:\s{0,8}(?<v>" + Quoted + ")"),
        Make(@"\bAuthorization\b[\\`]?[""']?\s{0,8}[:=]\s{0,8}[\\`]?[""']?(?:Basic|Bearer|Token|NTLM|Negotiate)\s{1,8}(?<v>[A-Za-z0-9+/=._~-]{6,})"),
        Make(@"<(?:\w{1,20}:)?(?:\w{0,40}Password|keyMaterial)\b[^<>\r\n]{0,80}>(?<v>[^<\r\n]{1,256})</"),
        // $user.SetPassword('…'), .Invoke("SetPassword", "…"), .ChangePassword("…", "…"), objUser.SetPassword "…"
        Make(@"\b(?:Set|Change)Password\b(?:[""']?\s{0,8}[(,]|\s)\s{0,8}[@(]{0,3}\s{0,8}(?<v>" + Quoted + @")(?:\s{0,8},\s{0,8}(?<v>" + Quoted + "))?"),
        // the event 4103 tells what a PowerShell command was given: ParameterBinding(ConvertTo-SecureString): name="String"; value="…"
        Make(@"\b(?:ConvertTo-SecureString\)?:\s{0,8}name=""String""|name=""[\w-]{0,40}" + Word + @"\w{0,30}"");\s{0,8}value=""(?!System\.(?:Security\.SecureString|Management\.Automation\.PSCredential)"")(?<v>[^\r\n]{1,512}?)(?:""(?=[\s”;,)]|$)|…|$)"),
        Make(@"\bnetsh\b[^\r\n&|]{0,200}?\bkey(?:material)?\s{0,4}=\s{0,4}(?![""']?clear\b)(?<v>" + Quoted + @"|(?!•)[^\s;&|<>""'”]+)"),
        // what is sent through „|” to a program that waits for a password; „echo y | net use … /delete” is an answer
        Make(@"(?:(?<![\w-])(?:echo[.:(]?|Write-Output|Write-Host)[ \t]{1,8}(?:(?<v>" + Quoted + @")|(?<v>(?![•""']|(?:y|n|yes|no|d|da|nu)[ \t]{0,8}\|)[^\s|&<>][^|&<>\r\n]{0,255}?))|(?<v>" + Quoted + @"))[ \t]{0,8}\|"
            + @"(?=[^|&\r\n]{0,400}?(?:--?set-password\b|--password-stdin\b|\bnet1?(?:\.exe)?[""']?[ \t]{1,8}use\b|\bsudo[ \t]{1,8}-S\b|\bchpasswd\b))"),
    ];

    private static readonly Regex[] FormsByPlace =
    [
        // autologon.exe NAME DOMAIN PASSWORD (Sysinternals); without „.exe” or „64” the word is also a setting of Windows
        Make(@"\bautologon(?:64a?(?:\.exe)?|\.exe)[\\`]?[""'”]?(?>(?:\s{1,8}[-/]accepteula)?)\s{1,8}" + OneWord + @"\s{1,8}" + OneWord + @"\s{1,8}" + ByPlace),
        Make(@"\bvncpasswd" + AfterName + @"\s{1,8}" + ByPlace),
        Make(@"\brclone" + AfterName + @"\s(?:[^\r\n&|;<>]{0,300}?\s)?(?:obscure\s{1,8}|config\s[^\r\n&|;<>]{0,400}?\spass(?:word)?2?(?:\s{1,8}|=))" + ByPlace),
        // bitsadmin /setcredentials JOB SERVER|PROXY BASIC|… NAME PASSWORD
        Make(@"\bbitsadmin" + AfterName + @"\s[^\r\n&|;<>]{0,200}?/setcredentials\s{1,8}" + OneWord + @"\s{1,8}(?:server|proxy)\s{1,8}(?:basic|digest|ntlm|negotiate|passport)\s{1,8}" + OneWord + @"\s{1,8}" + ByPlace),
        // „-k” is the password and „-K” the key itself; „-pass pass:…” is read with the other options
        Make(@"\bopenssl" + AfterName + @"\s[^\r\n&|;<>]{0,400}?(?<=\s)-k\s{1,8}" + ByPlace),
        // sqlplus NAME/PASSWORD@base, right after its options; „userid=” of the programs that export and import data
        Make(@"\b(?:sqlplusw?|expdp|impdp|sqlldr)" + AfterName + @"(?:(?:\s{1,8}-\w{1,15}(?:\s{1,8}(?:""[^""\r\n]{0,100}""|[\d.]{1,10}))?){0,8}\s{1,8}|[^\r\n&|;<>]{0,300}?\buserid=)"
            + @"[\\`]?[""']?(?!(?:și|si|sau|and|or)/)[\w.$#\[\]-]{1,64}/(?<v>" + Quoted + @"|(?![•/\s])(?:[^\s;&|<>""'”]{1,256}(?=@)|[^\s@;&|<>""'”]{1,256}))"),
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

    private static readonly SearchValues<char> MayHoldSecret = SearchValues.Create(":=|( \t\r\n");

    public static string Apply(string? text)
    {
        // every form needs a space, „:”, „=”, „|” or „(”: a name alone is not searched (this runs for every live alert)
        if (string.IsNullOrEmpty(text) || !text.AsSpan().ContainsAny(MayHoldSecret) && !text.Any(char.IsWhiteSpace)) return text ?? "";
        try { return Render(text, Find(text, 0)); }
        catch (RegexMatchTimeoutException) { return StartsWithProgram.Match(text) is { Success: true } m ? m.Groups["p"].Value + " " + NotChecked : NotChecked; }
    }
    private static readonly Regex StartsWithProgram = Make(@"^\s*(?<p>""[a-z]:\\[^""<>|&;=@:]{1,240}\.(?:exe|com|cmd|bat|ps1)""|(?:[a-z]:\\)?[\w\\.-]{1,240}\.(?:exe|com|cmd|bat|ps1))(?=\s)");

    /// <summary>
    /// The arguments of a program as they are shown, when a source keeps the two apart (a scheduled task, a shortcut, a jump list): what a word means is told by the program, so
    /// „user ana Parola /add” alone looks like nothing.
    /// </summary>
    public static string Arguments(string? program, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return arguments ?? "";
        var before = string.IsNullOrWhiteSpace(program) ? "" : program.Trim() + " ";
        try { return Render(before + arguments, Find(before + arguments, 0), before.Length); }
        catch (RegexMatchTimeoutException) { return NotChecked; }
    }

    /// <summary>True when a password was hidden in one of the texts: the document then says <see cref="Notice"/>.</summary>
    public static bool AnyHidden(IEnumerable<string?> texts) => texts.Any(t => t is not null && t.Contains(Hidden, StringComparison.Ordinal));

    /// <summary>Where the passwords of a text stand.</summary>
    internal static List<(int Start, int End)> Find(string text, int depth)
    {
        var searched = new SearchedText(text);
        void Add(Capture v) => HideAt(v.Value, v.Index);
        void HideAt(string value, int at)
        {
            if (IsPathOrAddress(value)) return;
            int end = at + value.Length;
            bool quoted = SecretWords.IsQuote(text[end - 1]);
            // cmd knows only „"” as a quotation mark, and „""” opens nothing there: an operator between others can start a second command
            bool doubled = value.Length > 4 && text[at] == '"' && text[at + 1] == '"';
            if (text[end - 1] == '"' && !doubled && searched.CommandEnd(at, end) < 0) searched.HideText(at, end);
            else if (SecretWords.HidePieces(searched, at, end) == end && !quoted) SecretWords.Rest(searched, end, text.Length, inBlock: true);
        }
        foreach (var form in Forms.Concat(FormsByPlace))
            foreach (Match m in form.Matches(text))
                foreach (Capture v in m.Groups["v"].Captures) Add(v);
        int read = 0;
        foreach (Match m in Assignment.Matches(text))
            if (m.Index >= read) read = Assign(text, m, Add);
        if (CredentialNearby.IsMatch(text))
        {
            var names = new HashSet<string>(SecretVariables, StringComparer.OrdinalIgnoreCase);
            foreach (Match used in UsedAsSecret.Matches(text)) names.Add(used.Groups["n"].Value);
            foreach (Match m in Assigned.Matches(text)) if (names.Contains(m.Groups["n"].Value)) Add(m.Groups["v"]);
        }
        FieldsApart(searched, depth, HideAt);
        new SecretWords(searched, depth).Read(0, text.Length);
        for (int i = 0; i < searched.Runs.Count; i++) new SecretWords(searched, depth + 1).Read(searched.Runs[i].Start, searched.Runs[i].End);   // reading one can add another
        return searched.Hide;
    }

    // „Command=…net.exe; …; Arguments=user ana …”, as a quote writes the fields of a task or a shortcut, and the same two in the XML of a task
    private static readonly Regex ProgramField = Make(@"(?:(?:^|[;„(]\s{0,2}|\s)(?:Command|LnkTarget|Target)=|<Command>\s{0,8})(?<v>""[^""\r\n]{1,300}""|[^;<>\r\n]{1,300})");
    private static readonly Regex ArgumentsField = Make(@"(?:(?:^|[;„(]\s{0,2})Arguments=|<Arguments>)(?<v>[^<\r\n]*?)(?=;\s[A-Za-z]\w{1,40}=|<|[\r\n]|$)");
    private static void FieldsApart(SearchedText searched, int depth, Action<string, int> hideAt)
    {
        if (!searched.Text.Contains("Arguments", StringComparison.OrdinalIgnoreCase)) return;
        var programs = ProgramField.Matches(searched.Text).Select(m => m.Groups["v"]).ToList();
        if (programs.Count == 0) return;
        int next = 0;
        foreach (Match m in ArgumentsField.Matches(searched.Text))
        {
            var v = m.Groups["v"];
            while (next < programs.Count && programs[next].Index < v.Index) next++;
            var program = programs[Math.Max(0, next - 1)].Value;                         // the program before it, else the first one after
            new SecretWords(searched, depth + 1).ReadAfter(program, v.Index, v.Index + v.Length);
            foreach (var form in FormsByPlace)
                foreach (Match found in form.Matches(program + " " + v.Value))
                    if (found.Groups["v"] is { } value && value.Index > program.Length) hideAt(value.Value, v.Index + value.Index - program.Length - 1);
        }
    }

    /// <summary>Returns where the value ends: what stands inside it is not read again.</summary>
    private static int Assign(string text, Match m, Action<Capture> add)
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

    /// <summary>The text from a place on, with „•••” where a password stands.</summary>
    private static string Render(string text, List<(int Start, int End)> hide, int from = 0)
    {
        if (hide.Count == 0) return from == 0 ? text : text[from..];
        var shown = new StringBuilder(text.Length);
        int at = from, covered = -1;
        foreach (var (start, end) in hide.Where(h => h.End > from).OrderBy(h => h.Start))
        {
            if (start > covered) shown.Append(text, at, Math.Max(start, from) - at).Append(Hidden);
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
