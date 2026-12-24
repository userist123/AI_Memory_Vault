using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Registers;

/// <summary>One person with ONE clearance (a person with several clearances has several rows). Cells are text as typed; lists are separated by ; or |.</summary>
public sealed class UserRow
{
    public string Person { get; set; } = "";
    public string Accounts { get; set; } = "";
    public string Sids { get; set; } = "";
    public string Clearance { get; set; } = "";
    public string ClearanceValidFrom { get; set; } = "";
    public string ClearanceValidTo { get; set; } = "";
    public string NeedToKnow { get; set; } = "";
    public string ZonesAllowed { get; set; } = "";
    /// <summary>Schema 1.1 (planner #10 item 4, matrix row 31): date of the person's last training (yyyy-MM-dd); optional, blank in a 1.0 file.</summary>
    public string LastTraining { get; set; } = "";
    /// <summary>Schema 1.1: date the confidentiality pledge was signed (yyyy-MM-dd); optional, blank in a 1.0 file.</summary>
    public string PledgeSigned { get; set; } = "";

    [JsonIgnore] public List<string> AccountList => RegisterRules.SplitList(Accounts);
    [JsonIgnore] public List<string> SidList => RegisterRules.SplitList(Sids);
    [JsonIgnore] public List<string> ZoneList => RegisterRules.SplitList(ZonesAllowed);
    [JsonIgnore] public SecrecyLevel? Level => SecrecyLevels.TryParse(Clearance, out var l) ? l : null;
}

/// <summary>
/// Users and clearances (owner decision 17): clearances and need-to-know are entered MANUALLY by the global administrator. Only the signed-in global administrator
/// may edit it (decision 33; <see cref="OperatorIdentity"/>); the register stays data plus an audit chain (see <see cref="EditNotice"/>).
/// </summary>
public sealed class UsersRegister : IRegisterData
{
    /// <summary>1.1 added the two last columns (LastTraining, PledgeSigned); a 1.0 file loads with them blank and is written as 1.1 on the next change.</summary>
    public const string CurrentSchemaVersion = "1.1";
    /// <summary>A training or pledge date up to this many days after today is accepted (clock offsets), as for the backups register.</summary>
    public const int FutureToleranceDays = 1;
    public const string DefaultFileName = "users.json";
    public const string EditNotice = "editare permisă numai administratorului global autentificat (card + PIN; administratorul principal poate folosi și contul + parola)";
    public static readonly string[] ColumnNames = ["Person", "Accounts", "Sids", "Clearance", "ClearanceValidFrom", "ClearanceValidTo", "NeedToKnow", "ZonesAllowed", "LastTraining", "PledgeSigned"];

    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = CurrentSchemaVersion;
    public DateTimeOffset? UpdatedUtc { get; set; }
    public List<UserRow> Rows { get; set; } = [];

    [JsonIgnore] public string Kind => "users";

    /// <summary>
    /// The person an account or SID belongs to („LAB\ion.popescu”, „ion.popescu@lab.local” and „ion.popescu” are the same account), or null. Used to name
    /// people in the plain sentence of a finding; the logs show the account, the register says whose it is. An account that the register gives to more than one
    /// person names nobody: the first one found would be an accusation by chance (<see cref="SharedAccounts"/> says it on both rows).
    /// </summary>
    public string? PersonOf(string account)
    {
        static string Short(string a)
        {
            var s = a.Trim();
            if (s.Contains('\\')) s = s[(s.LastIndexOf('\\') + 1)..];
            if (s.Contains('@')) s = s[..s.IndexOf('@')];
            return s;
        }
        if (string.IsNullOrWhiteSpace(account)) return null;
        var key = Short(account);
        List<string> Persons(Func<UserRow, bool> holds) => Rows.Where(r => r.Person.Trim().Length > 0 && holds(r)).Select(r => r.Person.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var found = Persons(r => r.SidList.Any(s => s.Equals(account.Trim(), StringComparison.OrdinalIgnoreCase)));
        if (found.Count == 0) found = Persons(r => r.AccountList.Any(a => RegisterRules.SameAccount(a, account)));
        if (found.Count == 0) found = Persons(r => r.AccountList.Any(a => Short(a).Equals(key, StringComparison.OrdinalIgnoreCase)));
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>A warning on every row whose account (or SID) the register also gives to another person; it names them all.</summary>
    public List<RegisterIssue> SharedAccounts()
    {
        var found = new List<RegisterIssue>();
        var rows = Rows.Select((r, i) => (Row: r, Line: i + 1)).Where(x => x.Row.Person.Trim().Length > 0).ToList();
        foreach (var x in rows)
        {
            var mine = x.Row.AccountList.Select(a => (Value: a, Sid: false)).Concat(x.Row.SidList.Select(s => (Value: s, Sid: true)));
            foreach (var (value, sid) in mine)
            {
                var people = rows.Where(o => sid ? o.Row.SidList.Contains(value, StringComparer.OrdinalIgnoreCase) : o.Row.AccountList.Any(a => RegisterRules.SameAccount(a, value)))
                    .Select(o => o.Row.Person.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (people.Count > 1)
                    found.Add(new RegisterIssue(Title, x.Line, $"{(sid ? "SID-ul" : "contul")} „{value}” este trecut la mai multe persoane: {string.Join(", ", people)}; în constatări nu este atribuit niciuneia", false));
            }
        }
        return found;
    }
    [JsonIgnore] public string Title => "Registru utilizatori";
    [JsonIgnore] public string FileName => DefaultFileName;
    [JsonIgnore] public IReadOnlyList<string> Columns => ColumnNames;
    [JsonIgnore] public bool IsDefined => Rows.Count > 0;

    public List<string[]> Cells() => Rows.Select(r => new[] { r.Person, r.Accounts, r.Sids, r.Clearance, r.ClearanceValidFrom, r.ClearanceValidTo, r.NeedToKnow, r.ZonesAllowed, r.LastTraining, r.PledgeSigned }).ToList();

    public void SetCells(IEnumerable<IReadOnlyList<string>> rows) =>
        Rows = rows.Select(r => Enumerable.Range(0, ColumnNames.Length).Select(i => i < r.Count ? (r[i] ?? "").Trim() : "").ToArray())
                   .Select(c => RegisterRules.NormalizeDates(ColumnNames, c))
                   .Select(c => new UserRow { Person = c[0], Accounts = c[1], Sids = c[2], Clearance = c[3], ClearanceValidFrom = c[4], ClearanceValidTo = c[5], NeedToKnow = c[6], ZonesAllowed = c[7], LastTraining = c[8], PledgeSigned = c[9] })
                   .ToList();

    public List<(string Message, bool IsError)> ValidateRow(IReadOnlyList<string> c, IReadOnlyList<string[]> previousRows)
    {
        // a row of the older 8-column shape (a caller that passes fewer cells) has blank training and pledge cells
        if (c.Count < ColumnNames.Length) c = [.. c, .. Enumerable.Repeat("", ColumnNames.Length - c.Count)];
        var m = new List<(string, bool)>();
        void Err(string s) => m.Add((s, true));
        void Warn(string s) => m.Add((s, false));
        bool Empty(string v) => string.IsNullOrWhiteSpace(v);
        if (Empty(c[0])) Err("persoana lipsește");
        var accounts = RegisterRules.SplitList(c[1]);
        var sids = RegisterRules.SplitList(c[2]);
        if (accounts.Count == 0 && sids.Count == 0) Err("cel puțin un cont (sau un SID) este obligatoriu");
        foreach (var a in accounts.Where(RegisterRules.BadAccount)) Err($"contul „{a}” trebuie scris DOMENIU\\utilizator sau utilizator");
        foreach (var s in sids.Where(s => !RegisterRules.IsSid(s))) Err($"SID-ul „{s}” nu este de forma S-1-5-21-…");
        if (Empty(c[3]))
        {
            if (!Empty(c[0])) Warn("nicio abilitare înregistrată: persoana nu are nivel de acces la informații clasificate în acest registru");
        }
        else if (SecrecyLevels.IsUnclassifiedMarking(c[3])) Err($"„{c[3]}” nu este un nivel de clasificare: nu există nivel neclasificat; lăsați câmpul gol dacă persoana nu are abilitare");
        else if (!SecrecyLevels.TryParse(c[3], out _)) Err($"nivelul de acces „{c[3]}” nu este cunoscut (NATO, UE sau nivel național)");
        DateOnly from = default, to = default;
        bool hasFrom = !Empty(c[4]), hasTo = !Empty(c[5]);
        bool okFrom = !hasFrom || RegisterRules.TryDate(c[4], out from), okTo = !hasTo || RegisterRules.TryDate(c[5], out to);
        if (!okFrom) Err($"data „{c[4]}” nu este în formatul yyyy-MM-dd (abilitare valabilă de la)");
        if (!okTo) Err($"data „{c[5]}” nu este în formatul yyyy-MM-dd (abilitare valabilă până la)");
        if (hasFrom && hasTo && okFrom && okTo && to < from) Err("sfârșitul valabilității precedă începutul");
        var latest = DateOnly.FromDateTime(DateTime.Now).AddDays(FutureToleranceDays);
        void DateCell(string v, string what)
        {
            if (Empty(v)) return;
            if (!RegisterRules.TryDate(v, out var d)) Err($"data „{v}” nu este în formatul yyyy-MM-dd ({what})");
            else if (d > latest) Warn($"data „{v}” este în viitor ({what}); ceasul stației poate fi în urmă, iar controlul U07 nu o numără");
        }
        DateCell(c[8], "ultima instruire");
        DateCell(c[9], "angajament semnat");
        if (!Empty(c[3]) && previousRows.Any(p => p[0].Trim().Equals(c[0].Trim(), StringComparison.OrdinalIgnoreCase) && p[3].Trim().Equals(c[3].Trim(), StringComparison.OrdinalIgnoreCase)))
            Warn($"persoana „{c[0]}” are același nivel înregistrat de mai multe ori");
        return m;
    }

    public List<RegisterIssue> Validate()
    {
        var issues = new List<RegisterIssue>();
        var cells = Cells();
        for (int i = 0; i < cells.Count; i++)
            foreach (var (msg, err) in ValidateRow(cells[i], cells.Take(i).ToList())) issues.Add(new RegisterIssue(Title, i + 1, msg, err));
        issues.AddRange(SharedAccounts());
        return issues;
    }

    /// <summary>A clearance that ends within this many days is named ahead of time.</summary>
    public const int ExpiryNoticeDays = 60;

    /// <summary>Valid rows that need attention: per person and level the latest end of a clearance, per person the latest training. Never an error.</summary>
    public List<RegisterIssue> Reminders(DateOnly today, int trainingMaxAgeDays)
    {
        var found = new List<RegisterIssue>();
        var rows = Rows.Select((r, i) => (Row: r, Line: i + 1)).Where(x => x.Row.Person.Trim().Length > 0).ToList();
        void Warn(int line, string message) => found.Add(new RegisterIssue(Title, line, message, false));

        foreach (var g in rows.Where(x => x.Row.Clearance.Trim().Length > 0).GroupBy(x => (x.Row.Person.Trim().ToUpperInvariant(), x.Row.Clearance.Trim().ToUpperInvariant())))
        {
            if (g.Any(x => x.Row.ClearanceValidTo.Trim().Length == 0)) continue;   // one row of this level has no end
            var dated = g.Select(x => (x.Row, x.Line, Ok: RegisterRules.TryDate(x.Row.ClearanceValidTo, out var d), To: d)).Where(x => x.Ok).ToList();
            if (dated.Count == 0) continue;
            var last = dated.MaxBy(x => x.To);
            var who = $"abilitarea {last.Row.Clearance.Trim()} a persoanei „{last.Row.Person.Trim()}”";
            if (last.To < today) Warn(last.Line, $"{who} a expirat la {last.To:yyyy-MM-dd}");
            else if (last.To <= today.AddDays(ExpiryNoticeDays)) Warn(last.Line, $"{who} expiră la {last.To:yyyy-MM-dd} (în cel mult {ExpiryNoticeDays} de zile)");
        }

        foreach (var g in rows.GroupBy(x => x.Row.Person.Trim().ToUpperInvariant()))
        {
            var dated = g.Select(x => (x.Row, x.Line, Ok: RegisterRules.TryDate(x.Row.LastTraining, out var d), On: d)).Where(x => x.Ok).ToList();
            if (dated.Count == 0) continue;
            var last = dated.MaxBy(x => x.On);
            if (today.DayNumber - last.On.DayNumber > trainingMaxAgeDays)
                Warn(last.Line, $"ultima instruire a persoanei „{last.Row.Person.Trim()}” ({last.On:yyyy-MM-dd}) este mai veche decât termenul de {LogAnalyzer.Dfir.Language.RoText.Count(trainingMaxAgeDays, "zi", "zile")}");
        }
        return found.OrderBy(i => i.Line).ToList();
    }

    /// <summary>Rows whose account list or SID list names this account (DOMAIN\user, user) or SID.</summary>
    public IEnumerable<UserRow> ForAccount(string account, string sid = "") =>
        Rows.Where(r => r.AccountList.Any(a => RegisterRules.SameAccount(a, account)) ||
                        (sid.Length > 0 && r.SidList.Any(s => s.Equals(sid.Trim(), StringComparison.OrdinalIgnoreCase))));
}
