using System.Text;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// The pseudonyms and the names as words of a text. Two rules hold for every output: a word is left alone as a pseudonym only when this masker issued it, and no issued pseudonym is, in any
/// spelling, a name or a word of the case (a station can be called „STATIE-01”, an account „utilizator-5”; whoever chose the name does not choose what the reader learns).
/// </summary>
public sealed partial class PiiMasker
{
    // ---- the pseudonyms ----

    private const string MailSuffix = "@mascat.invalid";
    private static readonly string[] PseudonymWords = ["Utilizator", "Statie", "IP", "SID", "email", "Serial", "Domeniu", "MAC"];

    private readonly HashSet<string> _issued = new(StringComparer.Ordinal);
    /// <summary>Numbers never given, „statie2”: a name of the case reads so („Statie-2”, „STAȚIE-02”, „statie02”).</summary>
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _last = new(StringComparer.Ordinal);
    /// <summary>Grows with every name learned or renumbered.</summary>
    private int _changes;

    private string Issue(string word, string suffix = "")
    {
        int n = _last.GetValueOrDefault(word);
        do n++; while (_taken.Contains(TakenKey(word, n.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        _last[word] = n;
        _issued.Add($"{word}-{n}");
        return $"{word}-{n}{suffix}";
    }

    private string NewUser() => Issue("Utilizator");

    private static string TakenKey(string word, string number) => word.ToLowerInvariant() + number;

    /// <summary>Where the pseudonym that begins here ends („Utilizator-12”, „email-3@mascat.invalid”); 0 when this masker issued none that reads so.</summary>
    private int IssuedEnd(string s, int at)
    {
        int dash = at;
        while (dash < s.Length && char.IsAsciiLetter(s[dash])) dash++;
        if (dash == at || dash + 1 >= s.Length || s[dash] != '-' || !char.IsAsciiDigit(s[dash + 1])) return 0;
        int end = dash + 1;
        while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
        if (end < s.Length && IsWordChar(s[end]) || !_issued.GetAlternateLookup<ReadOnlySpan<char>>().Contains(s.AsSpan(at, end - at))) return 0;
        return s.AsSpan(end).StartsWith(MailSuffix, StringComparison.Ordinal) ? end + MailSuffix.Length : end;
    }

    private bool IsIssued(string s) => IssuedEnd(s, 0) > 0;

    /// <summary>
    /// An original text of the case: what reads there like a pseudonym („Statie-2” of the evidence) is not one, so its number is never given. Called with everything the case holds before the
    /// first pseudonym is issued; a number already given is taken back.
    /// </summary>
    private void Reserve(string? text, bool takeBack = true)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int dash = text.IndexOf('-'); dash >= 0; dash = text.IndexOf('-', dash + 1))
        {
            if (dash + 1 >= text.Length || !char.IsAsciiDigit(text[dash + 1])) continue;
            int from = dash, to = dash + 1;
            while (from > 0 && dash - from < 24 && !char.IsAsciiDigit(text[from - 1]) && (IsWordChar(text[from - 1]) || char.GetUnicodeCategory(text[from - 1]) == System.Globalization.UnicodeCategory.NonSpacingMark)) from--;
            if (from == dash) continue;
            while (to < text.Length && char.IsAsciiDigit(text[to])) to++;
            Take(text[from..dash], text[(dash + 1)..to], takeBack);
        }
    }

    /// <summary>A name that a field of the case gives: also „STATIE01” and „statie_1” read like the pseudonym „Statie-1”.</summary>
    private void ReserveName(string name)
    {
        Reserve(name);
        int digits = name.Length;
        while (digits > 0 && char.IsAsciiDigit(name[digits - 1])) digits--;
        if (digits < name.Length) Take(new string(name[..digits].Where(c => c is not ('-' or '_' or ' ' or '.')).ToArray()), name[digits..], true);
    }

    private void Take(string word, string number, bool takeBack)
    {
        number = number.TrimStart('0');
        if (number.Length == 0 || Array.Find(PseudonymWords, w => NameSpelling.Same.Equals(w, word)) is not { } like) return;
        var pseudonym = like + "-" + number;
        bool given = _issued.Contains(pseudonym);
        if (given && !takeBack || !_taken.Add(TakenKey(like, number)) || !given) return;
        // whoever had this pseudonym gets another one
        _issued.Remove(pseudonym);
        foreach (var (_, map) in Maps())
        {
            var had = map.Where(kv => kv.Value == pseudonym || kv.Value == pseudonym + MailSuffix).ToList();
            if (had.Count == 0) continue;
            var other = Issue(like, had[0].Value[pseudonym.Length..]);
            foreach (var kv in had) Put(map, kv.Key, other);
        }
    }

    private string Pseudo(Dictionary<string, string> map, string value, string word, string suffix = "")
    {
        value = value.Trim();
        if (value.Length == 0 || IsIssued(value)) return value;
        if (!map.TryGetValue(value, out var p)) Put(map, value, p = Issue(word, suffix));
        return p;
    }

    // ---- the names of the case, as words ----

    /// <summary>The folded names of each kind in order: a name is found by its first letters without reading all of them.</summary>
    private readonly Dictionary<Dictionary<string, string>, SortedSet<string>> _sorted = [];
    private readonly NameIndex _known = new();

    private void Put(Dictionary<string, string> map, string name, string pseudonym)
    {
        _changes++;
        if (map.TryAdd(name, pseudonym))
        {
            if (!_sorted.TryGetValue(map, out var sorted)) _sorted[map] = sorted = new(StringComparer.Ordinal);
            sorted.Add(NameSpelling.Fold(name));
            if (ReferenceEquals(map, _serials)) IndexSerial(name);
        }
        else map[name] = pseudonym;
        if (ReferenceEquals(map, _users) && name.Length >= 2) _known.Add(name, Kind.User);
        if (ReferenceEquals(map, _hosts) && name.Length >= 2 && name.Any(char.IsLetter))
        {
            _known.Add(name, Kind.Station);
            if (name.Length == 15) _known.Cut.Add(NameSpelling.Fold(name));
        }
    }

    /// <summary>The pseudonym of the only name of a kind that begins so. When two begin so, the piece gets a pseudonym of its own: it never points to the wrong one. Null = none does.</summary>
    private string? Beginning(Dictionary<string, string> map, string piece)
    {
        var folded = NameSpelling.Fold(piece);
        if (folded.Length < 3 || !_sorted.TryGetValue(map, out var sorted)) return null;
        string? found = null;
        foreach (var name in sorted.GetViewBetween(folded, folded + '\uffff'))
            if (found is null) found = map[name];
            else if (found != map[name]) return Pseudo(map, piece, found[..found.IndexOf('-')], found.EndsWith(MailSuffix, StringComparison.Ordinal) ? MailSuffix : "");
        return found;
    }

    private enum Kind { User, Station, Domain }

    private sealed class NameEntry(string folded)
    {
        private readonly HashSet<(Kind, string)> _spelled = [];
        public string Folded { get; } = folded;
        public bool User { get; private set; }
        public bool Station { get; private set; }
        public bool Domain { get; private set; }
        /// <summary>A word of a language („server”, „arhiva”), not only a name: the case also tells the name by how it writes it.</summary>
        public bool IsWord { get; init; }
        /// <summary>A word of ordinary sentences („arhiva”, „raport”) or a number: a name only where the text says so („contul arhiva”). So is an account of two letters.</summary>
        public bool OnlyAnnounced { get; init; }
        /// <summary>„contul care …”, „contul local”: after such a word only „contul „local””, „cont: local” names the account.</summary>
        public bool OnlyMarked { get; init; }
        /// <summary>Can stand joined to a number („CV_popescu2024.docx”); „ada” and „decada” cannot, they are pieces of hexadecimal values.</summary>
        public bool Joined { get; init; }
        /// <summary>Is found also inside a longer word where the case changes or a number ends („CVPopescu.docx”, „backupPC01.zip”): too long to be a piece of an ordinary word.</summary>
        public bool InsideWord { get; init; }
        /// <summary>„DC01” can stand by chance in a hexadecimal value.</summary>
        public bool IsHex { get; } = folded.All(char.IsAsciiHexDigit);

        public void Met(Kind kind, string text)
        {
            User |= kind == Kind.User; Station |= kind == Kind.Station; Domain |= kind == Kind.Domain;
            _spelled.Add((kind, text));
        }

        /// <summary>True when a field of the case writes the name exactly so.</summary>
        public bool IsWritten(string text) => _spelled.Contains((Kind.User, text)) || IsStationWritten(text);
        private bool IsStationWritten(string text) => _spelled.Contains((Kind.Station, text)) || _spelled.Contains((Kind.Domain, text));
        /// <summary>„ARHIVA” where the station is written so and the account of the same name is „arhiva”.</summary>
        public bool IsOnlyStation(string text) => IsStationWritten(text) && !_spelled.Contains((Kind.User, text));
    }

    /// <summary>
    /// The names of the case found by their first word and their length, the longest first. A case can have thousands of accounts and a timeline hundreds of thousands of texts: the time a text
    /// takes does not grow with the number of names, as it does when every name is one more branch of a pattern, also when all of them begin the same way („PC-0001”, „PC-0002”).
    /// </summary>
    private sealed class NameIndex
    {
        private readonly Dictionary<string, NameEntry> _entries = new(StringComparer.Ordinal);
        /// <summary>How long the names that begin with a word are.</summary>
        private readonly Dictionary<string, List<int>> _lengths = new(StringComparer.Ordinal);
        public bool IsEmpty => _entries.Count == 0;
        /// <summary>NetBIOS cuts a name at 15 characters: a longer word that begins so is the same station.</summary>
        public HashSet<string> Cut { get; } = new(StringComparer.Ordinal);

        /// <summary>Called for every name a field gives, also a known one: an ordinary word is told by its spelling.</summary>
        public void Add(string name, Kind kind)
        {
            var folded = NameSpelling.Fold(name);
            if (!_entries.TryGetValue(folded, out var entry))
            {
                bool ordinary = SentenceWords.Contains(folded), function = CommonWords.Contains(folded), follows = AfterAccount.Contains(folded);
                entry = _entries[folded] = new NameEntry(folded)
                {
                    IsWord = ordinary || function || follows, OnlyMarked = follows,
                    OnlyAnnounced = ordinary || follows || folded.All(char.IsAsciiDigit),
                    Joined = !ordinary && !function && !follows && folded.Length >= 3 && folded.All(c => char.IsLetter(c) || !IsWordChar(c)) && !folded.All(char.IsAsciiHexDigit),
                    InsideWord = !ordinary && !function && !follows && !ProgramWords.Contains(folded) && folded.Count(char.IsLetter) is var letters
                        && (letters >= ShortestJoined || letters >= 2 && folded.Any(char.IsAsciiDigit) && folded.Count(IsWordChar) >= 4),
                };
                if (folded.Length > 0)
                {
                    var first = IsWordChar(folded[0]) ? folded[..WordEnd(folded, 0)] : folded[..1];
                    if (!_lengths.TryGetValue(first, out var lengths)) _lengths[first] = lengths = [];
                    if (!lengths.Contains(folded.Length)) { lengths.Add(folded.Length); lengths.Sort((a, b) => b - a); }
                }
            }
            entry.Met(kind, name.Trim());
        }

        public bool BeginsWith(ReadOnlySpan<char> word) => _lengths.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(word);

        /// <summary>The names written in the folded text at „start”, where a word ends at „first”.</summary>
        public IEnumerable<NameEntry> At(string folded, int start, int first)
        {
            if (!_lengths.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(folded.AsSpan(start, first - start), out var lengths)) yield break;
            foreach (int length in lengths)
                if (start + length <= folded.Length && _entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(folded.AsSpan(start, length), out var entry)) yield return entry;
        }

        /// <summary>False for an ordinary word written otherwise than the case writes the name: the label „Raport” of a table is not the account „raport”.</summary>
        public bool IsNameAsWritten(string text) => !_entries.TryGetValue(NameSpelling.Fold(text), out var entry) || !entry.IsWord || entry.IsWritten(text);

        /// <summary>An account or a person known by exactly these letters, which are no ordinary word.</summary>
        public bool IsPerson(string folded) => _entries.TryGetValue(folded, out var entry) && entry is { User: true, IsWord: false, OnlyAnnounced: false } && folded.All(char.IsLetter);

        public bool IsStationAsWritten(string text) => _entries.TryGetValue(NameSpelling.Fold(text), out var entry) && entry.IsOnlyStation(text);
    }

    // the same edge as Left and Right
    private static bool IsWordChar(char c) => char.IsLetter(c) || char.IsNumber(c);

    private static int WordEnd(string s, int at)
    {
        while (at < s.Length && IsWordChar(s[at])) at++;
        return at;
    }

    private enum Said { Nothing, Account, Station }

    /// <summary>
    /// Replaces every name of the case written as a word, in any spelling, also inside „CV_popescu.docx”, „CV_popescu2024.docx” and „CASE-PC01-20261222”, never inside a longer word. The names are
    /// looked for in the folded copy of the text; what is not a name is copied from the original.
    /// </summary>
    private string MaskNames(string s)
    {
        if (_known.IsEmpty) return s;
        var cutNames = _known.Cut.GetAlternateLookup<ReadOnlySpan<char>>();
        var f = NameSpelling.Fold(s, out var at);
        StringBuilder? made = null;
        int copied = 0, end = 0, listEnd = -1;
        Span<int> edges = stackalloc int[LongestJoined + 1];
        var listed = Said.Nothing;   // the names after „conturile” are accounts up to the end of the list
        bool columned = false;       // „conturi: a; b”
        for (int i = 0; i < f.Length;)
        {
            int word = IsWordChar(f[i]) ? WordEnd(f, i) : i + 1, start = i;
            if (IssuedEnd(s, Original(i)) is > 0 and var issued)                              // an account called „serial” never breaks „Serial-3”
            {
                if (!InList(i) && !(listEnd >= 0 && listEnd == i - 1 && f[listEnd] == '\\')) { var before = SaidBefore(f, i); listed = before.Several ? before.What : Said.Nothing; columned = before.Marked; }
                i += issued - Original(i);
                listEnd = listed == Said.Nothing ? -1 : i;
                continue;
            }
            var pseudonym = NameAt(i, word);
            bool cut = pseudonym is null ? f.Length - i > 15 && IsWordChar(f[i]) && cutNames.Contains(f.AsSpan(i, 15)) : end - i == 15 && cutNames.Contains(f.AsSpan(i, 15));
            if (cut && !Keep.Contains(PiiCategory.Hosts))
            {
                for (end = i + 15; end < f.Length && (IsWordChar(f[end]) || f[end] == '-');) end++;
                var begins = f.Substring(i, 15);
                if (pseudonym is null || pseudonym == _hosts[begins]) pseudonym = LongStation(begins, s[Original(i)..Original(end)].TrimEnd('-'));
            }
            if (pseudonym is null && word - i is > 1 and <= LongestJoined && f.AsSpan(i, word - i).ContainsAnyInRange('0', '9'))
                for (; start < word; start++)                                                 // „CV2024popescu3”: a name can begin after a number and end before one
                {
                    if (!char.IsLetter(f[start]) || start > i && char.IsLetter(f[start - 1])) continue;
                    int letters = start;
                    while (letters < word && char.IsLetter(f[letters])) letters++;
                    if ((pseudonym = NameAt(start, letters)) is not null) break;
                }
            if (pseudonym is null && word - i is >= ShortestJoined and <= LongestJoined)
            {                                                                                 // „CVPopescu”, „backupPC01”: a name can begin and end where the case changes
                int count = 0;
                edges[count++] = i;
                for (int k = i + 1; k < word; k++) if (IsEdge(k)) edges[count++] = k;
                edges[count] = word;
                if (count > 1 && InHexValue(i, word)) count = 0;
                for (int a = 0; a < count && count > 1 && pseudonym is null; a++)
                    for (int b = count; b > a && pseudonym is null; b--)
                        if (edges[b] - edges[a] > 1) pseudonym = NameAt(start = edges[a], edges[b]);
                if (pseudonym is not null && f.Substring(i, word - i) is var joined && NamesOfPrograms.Any(joined.Contains)) pseudonym = null;
            }
            if (pseudonym is null && (pseudonym = Declined(i, word)) is not null) (start, end, listed, columned) = (i, word, Said.Nothing, false);
            if (pseudonym is null) { i = word; continue; }
            int from = Original(start);
            (made ??= new()).Append(s, copied, from - copied);
            if (start > i) made.Append('_');                                                  // „2024popescu” reads „2024_Utilizator-1”
            made.Append(pseudonym);
            if (end < f.Length && IsWordChar(f[end])) made.Append('_');                       // „Utilizator-1_2024”, never „Utilizator-12024”
            copied = Original(end);
            i = end;
            listEnd = listed == Said.Nothing ? -1 : end;
        }
        return made is null ? s : made.Append(s, copied, s.Length - copied).ToString();

        int Original(int folded) => at is null ? folded : folded < at.Length ? at[folded] : s.Length;
        bool InList(int start) => listEnd >= 0 && start > listEnd && start - listEnd <= 5 && f[listEnd..start] is var between && (ListSeparators.Contains(between) || columned && between is ";" or "; ");

        // the pseudonym of the longest name that begins at „start” with the word that ends at „first”; its end is left in „end”
        string? NameAt(int start, int first)
        {
            if (!_known.BeginsWith(f.AsSpan(start, first - start))) return null;
            (Said What, bool Several, bool Marked)? before = null;
            foreach (var n in _known.At(f, start, first))
            {
                int stop = start + n.Folded.Length;
                bool afterNumber = IsWordChar(n.Folded[0]) && start > 0 && IsWordChar(f[start - 1]), beforeNumber = IsWordChar(n.Folded[^1]) && stop < f.Length && IsWordChar(f[stop]);
                if ((afterNumber || beforeNumber) && (WordEnd(f, stop) - start > LongestJoined
                    || !(n.User && n.Joined && !(beforeNumber && char.IsLetter(f[stop])) && !(afterNumber && char.IsLetter(f[start - 1])))
                    && !(n.InsideWord && (!afterNumber || IsEdge(start)) && (!beforeNumber || IsEdge(stop)) && !(n.IsHex && InHexValue(start, stop))))) continue;
                var said = before ??= InList(start) ? (listed, true, columned) : SaidBefore(f, start);
                bool announced = said.What == Said.Account && n.User || said.What == Said.Station && (n.Station || n.Domain);
                bool atServer = n.User && stop < f.Length && f[stop] == '@';                    // „arhiva@srv01” is an account whatever stands before it
                if (atServer) announced = true;
                if (n.OnlyAnnounced || n.Folded.Length <= 2 && !n.Station ? !(announced && (atServer || said.Marked || !n.OnlyMarked)) && !IsWrittenAsName(n, start, stop)
                    : n.IsWord && !announced && !IsAloneAsSpelled(n, start, stop)) continue;
                // what the policy leaves readable is not looked for: the text keeps its own spelling
                bool user = n.User && !Keep.Contains(PiiCategory.Users), station = (n.Station || n.Domain) && !Keep.Contains(PiiCategory.Hosts);
                if (!user && !station) continue;
                end = stop;
                (listed, columned) = (said.Several ? said.What : Said.Nothing, said.Marked);
                // one name for an account and a station: the text says which, by its word or by its spelling
                if (user && station) user = atServer || said.What switch { Said.Station => false, Said.Account => true, _ => !n.IsOnlyStation(s[Original(start)..Original(stop)]) };
                return user ? _users[n.Folded] : _hosts.TryGetValue(n.Folded, out var h) ? h : _domains[n.Folded];
            }
            return null;
        }

        // „laptopul Popescului”, „contul Ioanei”, „Monicăi”: the genitive of a name, written with a capital („romanului” is a book). A short one („Anei”) only for the name of a person
        string? Declined(int start, int stop)
        {
            var word = f.AsSpan(start, stop - start);
            if (word.Length is < 4 or > LongestJoined || !char.IsUpper(s[Original(start)]) || Keep.Contains(PiiCategory.Users)) return null;
            foreach (var (ending, nominative) in Genitives)
            {
                if (!word.EndsWith(ending, StringComparison.Ordinal)) continue;
                var name = string.Concat(word[..^ending.Length], nominative);
                if (_known.IsPerson(name) && (name.Length >= ShortestJoined || name.Length >= 3 && _parts.Contains(name))) return _users[name];
            }
            return null;
        }

        // where one word ends and another begins with no sign between them: „cv|Popescu”, „CV|Popescu”, „POPESCU|cv”, „PC01|backup”
        bool IsEdge(int k)
        {
            char left = s[Original(k - 1)], here = s[Original(k)];
            if (!char.IsLetter(left) || !char.IsLetter(here)) return char.IsLetter(left) != char.IsLetter(here);
            return char.IsUpper(here) ? char.IsLower(left) || k + 1 < f.Length && char.IsLower(s[Original(k + 1)]) : char.IsUpper(left) && k > 1 && char.IsUpper(s[Original(k - 2)]);
        }

        bool InHexValue(int start, int stop)
        {
            while (start > 0 && IsWordChar(f[start - 1])) start--;
            return !f.AsSpan(start, WordEnd(f, stop) - start).ContainsAnyExcept("0123456789abcdef");
        }

        // a word that names a function („server”) is a name only when it stands alone and is written the same way
        bool IsAloneAsSpelled(NameEntry n, int start, int stop) =>
            n.IsWritten(s[Original(start)..Original(stop)]) && !(stop < f.Length && f[stop] is '_' or '-') && !(start > 0 && f[start - 1] is '_' or '-');

        // „Pe ARHIVA s-a conectat” names the station that the case writes in capitals; „RAPORT DE INVESTIGAȚIE” is a heading
        bool IsWrittenAsName(NameEntry n, int start, int stop)
        {
            if (!n.IsWord || n.OnlyMarked || !IsAloneAsSpelled(n, start, stop) || s[Original(start)..Original(stop)].Count(char.IsUpper) < 2) return false;
            bool Capitals(int from, int to) => to - from > 1 && !s[Original(from)..Original(to)].Any(char.IsLower);
            int before = start - 1, after = stop + 1;
            while (before > 0 && IsWordChar(f[before - 1])) before--;
            return !(start > 1 && f[start - 1] == ' ' && Capitals(before, start - 1)) && !(after < f.Length && f[stop] == ' ' && Capitals(after, WordEnd(f, after)));
        }
    }

    /// <summary>„Popescu-lui”, „Bogdan-ului”, „Elen-ei”, „Monic-ăi”, „Andree-i”, without their diacritics.</summary>
    private static readonly (string Ending, string Nominative)[] Genitives = [("lui", ""), ("ului", ""), ("ei", "a"), ("ai", "a"), ("i", "a")];

    /// <summary>A longer run of letters and digits is an encoded text: no file name and no word.</summary>
    private const int LongestJoined = 64;
    /// <summary>A shorter name joined to other letters is a piece of too many ordinary words („ion” in „VersionInfo”).</summary>
    private const int ShortestJoined = 5;

    private readonly Dictionary<string, string> _longStations = new(NameSpelling.Same);

    /// <summary>
    /// NetBIOS keeps the first 15 characters of a name. The longer name that begins with them is that station; a second one („LABORATOR-CENTRAL-02” after „LABORATOR-CENTRAL-01”) is another
    /// station and has a pseudonym of its own.
    /// </summary>
    private string LongStation(string begins, string name)
    {
        if (IsSameStation(name, begins)) return _hosts[begins];
        return _longStations.TryAdd(begins, name) || IsSameStation(name, _longStations[begins]) || IsSameStation(_longStations[begins], name) ? _hosts[begins] : Host(name);
    }

    private static bool IsSameStation(string text, string name) => text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (text.Length == name.Length || AfterStation.IsMatch(text, name.Length));

    // „LABORATOR-CENTRAL-01-20261222”, „…-01-copie”: the date or the word after the name of a station in the name of a file
    private static readonly System.Text.RegularExpressions.Regex AfterStation = Make(@"\G-(?:\d{6}|\p{L}{3})");
    private static readonly HashSet<string> ListSeparators = new(StringComparer.Ordinal) { ", ", ",", " si ", " sau ", " and ", " or ", "/", " / " };

    /// <summary>What the word before a name says it is („contul”, „stația”), whether it speaks of more than one, and whether a sign sets the name apart („cont: x”, „contul „x””).</summary>
    private static (Said What, bool Several, bool Marked) SaidBefore(string f, int at)
    {
        int end = at;
        bool marked = false;
        while (end > 0 && at - end < 6 && (f[end - 1] is ' ' or '\t' || (f[end - 1] is ':' or '=' or '(' or '"' or '\'' or '„' or '“' or '”' or '«') && (marked = true))) end--;
        int start = end;
        while (start > 0 && end - start < 20 && IsWordChar(f[start - 1])) start--;
        if (start == end || end == at) return default;
        var word = f.AsSpan(start, end - start);
        if (word is "name") { int gap = start; while (gap > 0 && f[gap - 1] is ' ' or '_') gap--; start = gap; while (start > 0 && IsWordChar(f[start - 1])) start--; word = f.AsSpan(start, gap - start); }
        return Accounts.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word) ? (Said.Account, SeveralOf.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word), marked)
             : Stations.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word) ? (Said.Station, SeveralOf.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word), marked) : default;
    }

    /// <summary>The longest account this text begins with, as a whole word; null = none.</summary>
    private string? AccountAtStart(string text)
    {
        var f = NameSpelling.Fold(text, out var at);
        if (f.Length == 0) return null;
        foreach (var n in _known.At(f, 0, IsWordChar(f[0]) ? WordEnd(f, 0) : 1))
        {
            int end = n.Folded.Length;
            if (!n.User || end < f.Length && (IsWordChar(f[end]) || f[end] == '.' && end + 1 < f.Length && IsWordChar(f[end + 1]))) continue;
            return end == f.Length ? text : text[..(at is null ? end : at[end])];
        }
        return null;
    }

    // ---- words ----

    private static HashSet<string> Words(string words) => new(words.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    // all of them folded: small letters without diacritics
    private static readonly HashSet<string> Accounts = Words("""
        cont contul contului conturi conturile conturilor utilizator utilizatorul utilizatorului utilizatori utilizatorii utilizatorilor operator operatorul operatorului user users username usernames localuser aduser
        account accounts accountname login logon runas targetusername subjectusername samaccountname membername defaultusername lastloggedonuser profil profilul profilului titular titularul titularului lui
        """);
    private static readonly HashSet<string> Stations = Words("""
        statie statia statiei statii statiile statiilor calculator calculatorul calculatorului calculatoare calculatoarele computer computerul computerului computers computername server serverul serverului servere serverele
        gazda gazdei host hostul hostname hosts workstation workstationname laptop laptopul laptopului pc sistemul sistemului masina domeniu domeniul domeniului domain
        """);
    private static readonly HashSet<string> SeveralOf = Words("conturi conturile conturilor utilizatori utilizatorii utilizatorilor users usernames accounts statii statiile statiilor calculatoare calculatoarele computers servere serverele hosts");

    /// <summary>What follows „contul” in an ordinary sentence („contul care a făcut acțiunea”, „contul local”).</summary>
    private static readonly HashSet<string> AfterAccount = Words("""
        care din pentru este e era sau sunt prin de la pe cu nu se al ai ale cel cea cei in si ce un o a cand dupa fara pana doar fost ar va poate the for and of to is was has by with from name type
        local locala public nou noua vechi veche intern interna extern externa personal secret tehnic activ inactiv curent logat conectat neconectat necunoscut atribuit observat implicit privilegiat temporar comun partajat
        dezactivat activat blocat sters creat folosit nefolosit windows microsoft propriu obisnuit normal standard respectiv acesta acestui
        """);

    /// <summary>
    /// Words of the sentences, headings and tables of a report. An account or a station named by one of them („arhiva”, „raport”) is masked where it stands as one: a column of accounts,
    /// „DOMENIU\arhiva”, „contul arhiva”; everywhere else it is the word.
    /// </summary>
    private static readonly HashSet<string> SentenceWords = Words("""
        acces act acte actiune activitate actualizare administrator administratori adresa alerta alerte an analist analiza angajat angajati anul aplicatie aplicatii aprovizionare arhiva arhivare arhive artefact
        asistent asistenta atasament atentie audio audit autorizare avertizare baza birou biroul browser buget cabinet cadru calculator calculatoare calitate cale camera casa casierie categorie caz cazuri certificat cheie chei
        clasa client clienti comanda comandant comenzi comercial compartiment concluzie concluzii conectare conexiune confidential configurare constatare constatari cont contabil contabilitate conturi control controale copie
        copiere copii corespondenta cronologie curier curs cursuri data date departament depozit descriere desktop deschidere destinatie detalii device diagrama director directie disc dispecer dispecerat dispozitiv dispozitive
        document documentare documente domain domeniu dosar dosare drepturi durata ecran echipa echipament echipamente elev elevi email eroare erori etaj eveniment evenimente evidenta fila filiala financiar finante fisier fisiere
        folder foldere foto furnizor garda gazda gestionar gestiune grup grupa grupuri imagine imagini import imprimanta imprimare incident incidente informatic informatica informatii instalare instructiuni instruire instruiri
        internet intrare intretinere inventar investigatie investigatii investigator iesire istoric jurnal jurnale juridic laborator lab laptop lista liste local logistica lucrare lucrari lucru magazie mail marcaj marketing masura
        masuri material materiale media medic medical medici medii mediu memorie mentenanta mesaj mesaje metoda monitor munca nesecret nivel nota numar nume obiect oaspete oaspeti ofiter oprire ora ore operational operativ
        operator operatori ordin pachet pagina parola parole partener partitie paza perioada permanenta persoana persoane planificare plan planuri plic poarta politica politici pornire port posta procedura proces procese
        productie profesor profil program programe proiect proiecte proba probe problema protectie protocol raport raportare raporte rapoarte raportul receptie registratura registre registru regula reguli remediere resurse retea
        retele rezerva rezultat rezultate sala salvare scanare scaner scop scriptura script scripturi secretar secretara secretariat sectie sectia sectiune securitate sediu sef semnatura serie seriile server servere service
        servicii serviciu sesiune sesiuni setari sistem sisteme site software solutie spatiu stare statie statia statii statistica stick stocare structura student studenti sudo sumar suport suporturi sursa surse tabel tastatura tehnica
        tehnician telefon temp termen test teste timp tip titlu total training transfer transferuri tura unelte unitate unitatea urgente urma urme usb user users utilizare utilizator utilizatori valoare vanzari verificare versiune
        video vizitator vizitatori volum volume zi ziua zona
        access account accounts alert alerts archive archives backup command common computer data default development download driver drivers event events file files folders general group groups guests hardware history home host human
        image images install job key keys kiosk library list lists log logs machine main management manager message messages mail network new office old password path policy print printer private process processes production
        project projects reception record records remote report reports resources rule rules sales scan security serial service services session sessions setup share shared source staff startup status storage store student students
        support system systems table task tasks teacher teachers title tool tools traffic training transfer update updates upload value version video web work worker
        """);

    /// <summary>Accounts and stations that have the name of a program or a word of its names: masked where they stand as a word, never inside „OracleService”, „OwnerSid” or „SetupWin10”.</summary>
    private static readonly HashSet<string> ProgramWords = Words("""
        oracle postgres postgresql mysql mariadb mongodb redis sqlserver mssqlserver elastic elasticsearch jenkins docker tomcat apache nginx nagios zabbix grafana prometheus splunk veeam citrix vmware vcenter hyperv gitlab github
        nexus sonar ansible puppet vagrant exchange sharepoint outlook office excel word chrome firefox adobe google microsoft windows defender python perl java node intel nvidia realtek lenovo epson canon brother xerox
        kaspersky bitdefender norton mcafee sophos symantec avast teams skype teamviewer anydesk rustdesk power shell framework toshiba samsung fujitsu
        win7 win8 win10 win11 win2008 win2012 win2016 win2019 win2022 win2025 office365 owner target subject action author caller creator member profile reader writer helper agent monitor player viewer editor studio explorer
        launcher updater installer
        """);
    /// <summary>Names of programs that hold the name of a person.</summary>
    private static readonly HashSet<string> NamesOfPrograms = Words("mariadb newroman turbopascal freepascal objectpascal pascalcase");

    /// <summary>What an account that is nobody's begins with: „svc_sqlserver” names a program, not a person.</summary>
    private static readonly HashSet<string> ServiceWords = Words("svc srv service services serviciu sa gmsa msa iis iusr iwam app apps application sql mssql db task tasks job bkp backup web bot system sys daemon nt asp aspnet sync msol aad exchange healthmailbox");

    /// <summary>Ranks and titles beside a person's name („cpt. ing. popescu ion”), and the small words of a description that is not a name („agent de pază”).</summary>
    private static readonly HashSet<string> Ranks = Words("""
        cpt mr maj maior lt slt locotenent col colonel lcol gen general cdor cam comandor amiral plt pltn plutonier adj adjutant sg sgt sergent serg cap caporal cpl fruntas frt sold soldat mm maistru sublocotenent capitan ing dr drd jr av prof lect
        conf ec insp agent comisar chestor subofiter subinspector pers psg domnul doamna dl dna dlui dnei domnisoara dra
        """);
}
