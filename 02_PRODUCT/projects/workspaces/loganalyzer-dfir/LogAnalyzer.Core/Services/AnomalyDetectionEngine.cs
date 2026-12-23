using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Three observations on single events: a long encoded or compressed text inside a command or a script, a program that carries the name of a Windows system process but does
    /// not stand where Windows keeps it, and a logon at night. They read the named fields of the event (<see cref="EventFacts"/>), never its whole message: the message of the most
    /// ordinary program start has a higher entropy than an encoded text. The page that counts these observations recognises them by „Entropie”, „Masquerading” and „Nocturnă” in the title.
    /// </summary>
    public class AnomalyDetectionEngine
    {
        /// <summary>Entropy from which a text in the Base64 alphabet (at most 6 bits per character) is taken for encoded or compressed data and not for words, numbers or a GUID.</summary>
        public const double EncodedEntropy = 4.8;
        /// <summary>The shortest text that is measured: identifiers, hashes and keys on an ordinary command line are shorter; in a script a text can be as long as its author likes.</summary>
        public const int LongInCommand = 100, LongInScript = 200;

        /// <summary>
        /// Calculează entropia Shannon a unui șir de caractere, în biți pe caracter. Valoarea spune cât de variate sunt caracterele, nu ce conține textul: și mesajul obișnuit al unui
        /// eveniment trece de 4,8, de aceea se măsoară numai un text lung, dintr-un singur argument, scris în alfabetul Base64.
        /// </summary>
        public static double CalculateShannonEntropy(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0.0;

            var frequencies = new Dictionary<char, int>();
            foreach (char c in text)
            {
                if (frequencies.ContainsKey(c)) frequencies[c]++;
                else frequencies[c] = 1;
            }

            double entropy = 0.0;
            int length = text.Length;

            foreach (var kvp in frequencies)
            {
                double probability = (double)kvp.Value / length;
                entropy -= probability * Math.Log2(probability);
            }

            return entropy;
        }

        /// <summary>
        /// The observations as alerts of a whole session: one for each event, up to <see cref="EachToldUpTo"/> of a kind on a station; the others of that kind are one more alert, which counts them.
        /// </summary>
        public sealed class Alerts
        {
            public const int EachToldUpTo = 200;

            private sealed class Kind
            {
                public readonly List<(long Place, int Order, DetectedIssue Alert)> Told = [];
                public readonly EventMatches Others = new();
            }

            private readonly Dictionary<(string Title, string Severity, string Station), Kind> _kinds = [];

            /// <param name="place">Where the event stands among all of the session; those with the lowest places are told one by one.</param>
            /// <param name="order">Which of the observations on the same event comes first.</param>
            public void Add(DetectedIssue observation, long place, int order)
            {
                var key = (observation.Title, observation.Severity, (observation.RelatedEvents[0].MachineName ?? "").ToUpperInvariant());
                if (!_kinds.TryGetValue(key, out var kind)) _kinds[key] = kind = new Kind();
                int at = kind.Told.Count;
                while (at > 0 && kind.Told[at - 1].Place > place) at--;
                kind.Told.Insert(at, (place, order, observation));
                if (kind.Told.Count <= EachToldUpTo) return;
                kind.Others.Add(kind.Told[EachToldUpTo].Alert.RelatedEvents[0], kind.Told[EachToldUpTo].Place);
                kind.Told.RemoveAt(EachToldUpTo);
            }

            public IEnumerable<DetectedIssue> Issues() => _kinds.Values.SelectMany(k => k.Told).OrderBy(t => t.Place).ThenBy(t => t.Order).Select(t => t.Alert)
                .Concat(_kinds.Values.Where(k => k.Others.Count > 0).OrderBy(k => k.Told[0].Place).ThenBy(k => k.Told[0].Order).Select(OthersOf));

            private static DetectedIssue OthersOf(Kind kind)
            {
                var like = kind.Told[0].Alert;
                var count = RoText.Count(kind.Others.Count, "eveniment", "evenimente");
                var issue = new DetectedIssue
                {
                    Title = $"Încă {count}: {like.Title}",
                    Severity = like.Severity,
                    Explanation = $"{EventRules.On(kind.Others.Earliest!)}, încă {count} de același fel, {EventSeries.Period(kind.Others.ToList().Select(e => e.TimeCreated))}. " +
                                  $"Alte {RoText.Number(EachToldUpTo)} au fiecare alerta ei, cu titlul „{like.Title}”, unde scrie ce înseamnă; alerta aceasta le numără pe celelalte.",
                    MitreTechniqueId = like.MitreTechniqueId,
                    MitreTacticName = like.MitreTacticName,
                    Status = AlertStatus.Nouă,
                };
                kind.Others.AttachTo(issue);
                return issue;
            }
        }

        /// <summary>
        /// Observațiile din evenimentele analizate, câte una pentru fiecare eveniment în care se văd.
        /// </summary>
        public List<DetectedIssue> DetectAnomalies(IEnumerable<ParsedEvent> events)
        {
            var anomalies = new List<DetectedIssue>();
            foreach (var ev in events)
            {
                if (EncodedTextIn(ev) is { } encoded) anomalies.Add(encoded);
                if (SystemNameElsewhere(ev) is { } masquerading) anomalies.Add(masquerading);
                if (NightLogon(ev) is { } night) anomalies.Add(night);
            }
            return anomalies;
        }

        // ---------------------------------------------------------------- encoded or compressed text

        private static readonly string[] PowerShell = ["powershell.exe", "pwsh.exe", "pwsh.dll"];

        /// <summary>Programs that run a text they are given. For these a text that decodes to readable text matters too; an updater that sends its own XML in Base64 does not.</summary>
        private static readonly string[] Interpreters =
            ["python.exe", "python3.exe", "pythonw.exe", "py.exe", "perl.exe", "ruby.exe", "node.exe", "php.exe", "cmd.exe", "bash.exe", "wsl.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe"];

        // what stands between spaces, quotation marks and brackets
        private static readonly Regex Word = new(@"[^\s""'`(),;|<>\[\]{}]+", RegexOptions.CultureInvariant);
        private static readonly Regex Base64Run = new(@"[A-Za-z0-9+/_-]+", RegexOptions.CultureInvariant);
        // three parts of Base64 joined by points: the access token of a sign-in
        private static readonly Regex AccessToken = new(@"(?<![\w-])(?=[\w-]*?eyJ)(?>[\w-]+)\.(?>[\w-]+)\.[\w-]", RegexOptions.CultureInvariant);
        // a here-string with Base64 lines of the same length is one text
        private static readonly Regex Base64LineEnd = new(@"(?<=[A-Za-z0-9+/]{40})\r?\n[ \t]*(?=[A-Za-z0-9+/=])", RegexOptions.CultureInvariant);

        private static DetectedIssue? EncodedTextIn(ParsedEvent ev)
        {
            if (EventFacts.Process(ev) is { } process)
            {
                var command = process.Command;
                if (Longest(command.Rest, LongInCommand, command.Is(Interpreters)) is { } argument)
                    return Encoded(ev, argument, $"{EventRules.On(ev)} a pornit {(command.Program.Length > 0 ? command.Program : "un program")}{EventRules.By(ev)} ({process.Where}). Linia de comandă conține", "în linia de comandă");
                // the text of powershell -EncodedCommand is a script of its own; the rules on commands already tell that it was encoded
                foreach (var shell in command.Nested().Prepend(command).Where(c => c.Is(PowerShell)))
                    if (EventRules.PowerShellArguments(shell).Encoded is { Length: >= LongInCommand } value && EventRules.Decoded(value) is { } script && Longest(new ScriptFact(script).Code, LongInScript, false) is { } inner)
                        return Encoded(ev, inner, $"{EventRules.On(ev)} a pornit PowerShell{EventRules.By(ev)} cu o comandă codificată ({process.Where}). Textul decodat al comenzii conține, la rândul lui,", "în linia de comandă");
                return null;
            }
            if (EventFacts.Script(ev) is { } logged && Longest(logged.Code, LongInScript, false) is { } literal)
                return Encoded(ev, literal, $"{EventRules.On(ev)} PowerShell a înregistrat un script (evenimentul 4104). Scriptul conține", "într-un script PowerShell");
            // a line of the PowerShell history brought by the triage collection
            if (ev.EventId == 20109 && EventFields.Xml(ev.XmlData, "Command") is { } typed && Longest(new ScriptFact(typed).Code, LongInScript, false) is { } text)
                return Encoded(ev, text, $"{EventRules.On(ev)} istoricul PowerShell adus de colectare are o comandă care conține", "într-o comandă PowerShell din istoric");
            return null;
        }

        private sealed record EncodedText(string Text, double Entropy, string Decoded);

        private static DetectedIssue Encoded(ParsedEvent ev, EncodedText found, string where, string place) => new()
        {
            Title = $"Text codificat sau comprimat {place} (Entropie Shannon peste 4,8)",
            Severity = "Medium",
            Explanation = $"{where} un text de {RoText.Count(found.Text.Length, "caracter", "caractere")} scris în Base64, cu entropia {found.Entropy.ToString("0.00", Ro)} (cel mult 6 pentru Base64): „{EventFacts.Shown(found.Text, 60)}”. {found.Decoded} " +
                          "Codificarea singură nu este o dovadă de atac: o folosesc și programele de instalare și de actualizare. Verificați ce este programul sau scriptul și de unde a primit acest text.",
            MitreTechniqueId = "T1027",
            MitreTacticName = EventRules.TacticOf("T1027"),
            Status = AlertStatus.Nouă,
            RelatedEvents = new List<ParsedEvent> { ev }
        };

        private static readonly CultureInfo Ro = CultureInfo.GetCultureInfo("ro-RO");

        /// <summary>The longest text that is encoded or compressed data. Left out: file paths, addresses, access tokens, pictures and certificates, and readable text unless an interpreter got it.</summary>
        private static EncodedText? Longest(string text, int least, bool readableToo)
        {
            if (text.Length < least) return null;
            EncodedText? best = null;
            foreach (Match word in Word.Matches(Base64LineEnd.Replace(text, "")))
            {
                // a file path is not a payload: whoever names a file could otherwise raise this at will (a \ before a quotation mark belongs to the quotation mark)
                if (word.Length < least || word.Value.Contains("://", StringComparison.Ordinal) || word.Value.TrimEnd('\\').Contains('\\') || AccessToken.IsMatch(word.Value)) continue;
                foreach (Match run in Base64Run.Matches(word.Value))
                    if (run.Length >= least && run.Length > (best?.Text.Length ?? 0) && IsMixed(run.Value) && CalculateShannonEntropy(run.Value) is >= EncodedEntropy and var entropy && Content(run.Value, readableToo) is { } content)
                        best = new EncodedText(run.Value, entropy, content);
            }
            return best;
        }

        /// <summary>Capitals, small letters and figures mixed as in encoded data; a path or a list of names has a separator every few letters and few figures.</summary>
        private static bool IsMixed(string run)
        {
            int upper = 0, lower = 0, digits = 0, signs = 0;
            foreach (var c in run)
                if (char.IsAsciiLetterUpper(c)) upper++; else if (char.IsAsciiLetterLower(c)) lower++; else if (char.IsAsciiDigit(c)) digits++; else signs++;
            return upper * 10 >= run.Length && lower * 10 >= run.Length && digits * 25 >= run.Length && signs * 12 <= run.Length;
        }

        private static readonly (byte[] Start, string? Meaning)[] KnownStarts =
        [
            ([0x89, 0x50, 0x4E, 0x47], null), ([0xFF, 0xD8, 0xFF], null), ([0x47, 0x49, 0x46, 0x38], null), ([0x00, 0x00, 0x01, 0x00], null),   // PNG, JPEG, GIF, icon: the pictures of a window
            ([0x30, 0x82], null), ([0x30, 0x81], null), ([0x30, 0x80], null),   // certificates, keys and signatures
            ([0x00, 0x00, 0x00, 0x07, 0x73, 0x73, 0x68], null), ([0x00, 0x00, 0x00, 0x0B, 0x73, 0x73, 0x68], null),   // public keys of ssh
            ([0x4D, 0x5A], "Primii octeți decodați sunt cei ai unui program Windows (MZ)."),
            ([0x1F, 0x8B], "Primii octeți decodați sunt cei ai unor date comprimate (gzip); conținutul lor nu se vede aici."),
            ([0x50, 0x4B, 0x03, 0x04], "Primii octeți decodați sunt cei ai unei arhive ZIP; conținutul ei nu se vede aici."),
        ];

        /// <summary>What the decoded bytes are, in one sentence; null when they need no attention.</summary>
        private static string? Content(string run, bool readableToo)
        {
            var bytes = Convert.FromBase64String(run[..(run.Length / 4 * 4)].Replace('-', '+').Replace('_', '/'));
            foreach (var (start, meaning) in KnownStarts)
                if (bytes.AsSpan().StartsWith(start)) return meaning;
            var sample = bytes.Take(600).ToArray();
            var text = (sample.Count(b => b == 0) > sample.Length / 3 ? Encoding.Unicode : Encoding.UTF8).GetString(sample);
            bool readable = text.Count(c => c is '\0' or '\t' or '\r' or '\n' || c is >= ' ' and < '\u0250' || c is >= '\u2010' and <= '\u2026') >= text.Length * 0.9;
            if (!readable) return "Octeții decodați nu sunt text și nu au începutul unui format cunoscut: pot fi date criptate sau comprimate.";
            return readableToo ? $"Textul decodat începe cu: „{EventFacts.Shown(text.Replace('\0', ' '), 200)}”." : null;
        }

        // ---------------------------------------------------------------- the name of a system process in another folder

        private static readonly HashSet<string> KnownSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "svchost.exe", "lsass.exe", "csrss.exe", "services.exe", "smss.exe",
            "wininit.exe", "winlogon.exe", "explorer.exe", "taskhostw.exe", "runtimebroker.exe"
        };

        private static readonly string[] SystemFolders = [@"\WINDOWS\SYSTEM32", @"\WINDOWS\SYSWOW64", @"\WINDOWS\SYSARM32", @"\WINDOWS\SYCHPE32", @"\WINDOWS\SYSNATIVE"];
        /// <summary>Where Windows keeps further copies of its programs, for its updates.</summary>
        private static readonly string[] ComponentFolders = [@"\WINDOWS\WINSXS\", @"\WINDOWS\SERVICING\", @"\WINDOWS\SOFTWAREDISTRIBUTION\", @"\WINDOWS\CBSTEMP\"];
        /// <summary>A whole Windows beside the running one: the new version during an upgrade, the recovery environment, the version before, the images of containers.</summary>
        private static readonly string[] OtherWindows = [@"\$WINDOWS.~BT\", @"\$WINDOWS.~WS\", @"\$WINREAGENT\", @"\WINDOWS.OLD\", @"\PROGRAMDATA\MICROSOFT\WINDOWS\CONTAINERS\", @"\PROGRAMDATA\DOCKER\WINDOWSFILTER\"];

        /// <summary>True when Windows keeps a program with this name in this folder (as <see cref="EventFacts.Folder"/> writes it).</summary>
        internal static bool IsWindowsPlace(string program, string folder)
        {
            if (OtherWindows.FirstOrDefault(o => folder.StartsWith(o, StringComparison.Ordinal)) is { } other && (folder[(other.Length - 1)..] + "\\").IndexOf(@"\WINDOWS\", StringComparison.Ordinal) is >= 0 and var at)
                folder = folder[(other.Length - 1 + at)..];
            return SystemFolders.Contains(folder, StringComparer.Ordinal) || ComponentFolders.Any(c => (folder + "\\").StartsWith(c, StringComparison.Ordinal))
                   || folder == @"\WINDOWS" && program.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static DetectedIssue? SystemNameElsewhere(ParsedEvent ev)
        {
            // 20107: a line of the list of running programs brought by the triage collection
            string? image = null, where = null;
            if (ev.EventId == 20107) (image, where) = (EventFields.Xml(ev.XmlData, "Path"), "lista programelor pornite, adusă de colectare");
            else if (ev.EventId is 4688 or 1 && EventFacts.Process(ev) is { } process) (image, where) = (process.Image, process.Where);
            var name = EventFacts.FileName(image);
            if (!KnownSystemProcesses.Contains(name)) return null;
            var folder = EventFacts.Folder(image);
            if (folder.Length == 0 || IsWindowsPlace(name, folder)) return null;   // without a folder nothing can be said
            // a product installed by an administrator can have a program with such a name
            bool installed = folder.StartsWith(@"\PROGRAM FILES\", StringComparison.Ordinal) || folder.StartsWith(@"\PROGRAM FILES (X86)\", StringComparison.Ordinal);
            return new DetectedIssue
            {
                Title = $"Program cu numele „{name}”, din alt folder decât cel al Windows (Masquerading)",
                Severity = installed ? "Medium" : "High",
                Explanation = $"{EventRules.On(ev)} programul „{EventFacts.Shown(image, 240)}” {(ev.EventId == 20107 ? "era pornit" : $"a fost pornit{EventRules.By(ev)}")} ({where}). " +
                              $"„{name}” este numele unui proces Windows, dar Windows îl ține {(name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ? "în folderul Windows" : "în System32")}, nu aici. " +
                              "Un program rău își ia uneori un astfel de nume ca să nu fie observat; numele și folderul singure nu o dovedesc. Verificați semnătura digitală și amprenta fișierului.",
                MitreTechniqueId = "T1036.005",
                MitreTacticName = EventRules.TacticOf("T1036.005"),
                Status = AlertStatus.Nouă,
                RelatedEvents = new List<ParsedEvent> { ev }
            };
        }

        // ---------------------------------------------------------------- logons at night

        /// <summary>
        /// A logon between 01:00 and 05:00, local time of this computer, of an account that can be a person's: context, never a finding. Left out are the logons whose type shows that
        /// nobody needs to be at the computer (services, scheduled tasks, mapped drives): Windows writes them all night.
        /// </summary>
        private static DetectedIssue? NightLogon(ParsedEvent ev)
        {
            if (ev.EventId != 4624 || ev.TimeCreated == default || EventFacts.Logon(ev) is not { IsPerson: true } logon || logon.Type is not null && !logon.IsInteractive) return null;
            var local = EventTimeText.ToUtc(ev.TimeCreated).ToLocalTime();
            if (local.Hour is < 1 or > 4) return null;
            return new DetectedIssue
            {
                Title = "Autentificare Nocturnă (între 01:00 și 05:00)",
                Severity = "Info",
                Explanation = $"{EventRules.On(ev)} contul „{EventFacts.Shown(EventFacts.Account(logon.User, logon.Domain), 120)}” s-a autentificat la {local:HH:mm:ss}, ora acestui calculator ({EventTimeText.Utc(ev.TimeCreated)}), {logon.How} (Security 4624). " +
                              "Context, nu constatare: neevaluat, ora nu este comparată aici cu un program de lucru. După o actualizare, Windows poate conecta singur ultimul utilizator.",
                Status = AlertStatus.Nouă,
                RelatedEvents = new List<ParsedEvent> { ev }
            };
        }
    }
}
