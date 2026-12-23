using System.Text.Json;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Auth;

/// <summary>
/// What differs between two lists of accounts, in sentences a person reads: accounts, names, roles, states, cards. The list holds no secret, so none can be in
/// a sentence. A value somebody typed into the file is cut and kept on one line: it goes on the screen and in the sealed audit.
/// </summary>
internal static class AccountsDifferences
{
    internal const int MostSentences = 40, MostCharacters = 60;

    public static IReadOnlyList<string> Between(AccountsFile before, AccountsFile now)
    {
        var said = new List<string>();
        var left = before.Accounts.ToList();
        foreach (var a in now.Accounts)
        {
            var was = left.FirstOrDefault(o => AuthService.SameName(o.Account, a.Account));
            if (was is null) { said.Add($"cont adăugat: {Cut(a.Account)} ({Role(a)}, {State(a.Disabled)}, {RoText.Count(a.Cards.Count, "card", "carduri")})"); continue; }
            left.Remove(was);                                                       // a second row with the same name is then an added account
            said.AddRange(OfAccount(was, a));
        }
        said.AddRange(left.Select(o => $"cont scos din listă: {Cut(o.Account)} ({Role(o)})"));
        if (said.Count == 0)
            said.Add(JsonSerializer.Serialize(before, Json.Line) == JsonSerializer.Serialize(now, Json.Line)
                ? "conturile, rolurile, stările și cardurile sunt aceleași; diferă numai scrierea fișierului"
                : "conturile, rolurile, stările și cardurile sunt aceleași; diferă ordinea lor sau versiunea listei");
        return said.Count <= MostSentences ? said : [.. said.Take(MostSentences), $"și încă {RoText.Count(said.Count - MostSentences, "diferență", "diferențe")}"];
    }

    private static IEnumerable<string> OfAccount(AuthAccount was, AuthAccount now)
    {
        var who = "contul " + Cut(now.Account);
        if (was.Account != now.Account) yield return $"{who}: numele contului era scris „{Cut(was.Account)}”";
        if (was.Role != now.Role) yield return $"{who}: rolul, din {Role(was)} în {Role(now)}";
        if (was.IsPrimaryAdmin != now.IsPrimaryAdmin) yield return $"{who}: {(now.IsPrimaryAdmin ? "a devenit administrator principal" : "nu mai este administrator principal")}";
        if (was.Disabled != now.Disabled) yield return $"{who}: starea, din {State(was.Disabled)} în {State(now.Disabled)}";
        if ((was.Person ?? "") != (now.Person ?? "")) yield return $"{who}: numele persoanei, din „{Cut(was.Person)}” în „{Cut(now.Person)}”";
        if (was.CreatedUtc != now.CreatedUtc) yield return $"{who}: data creării contului";
        foreach (var c in now.Cards)
        {
            var b = was.Cards.FirstOrDefault(x => x.Sha256Thumbprint == c.Sha256Thumbprint);
            if (b is null) yield return $"{who}: card adăugat ({Card(c)})";
            else if (b.Disabled != c.Disabled) yield return $"{who}: cardul {Card(c)}, din {State(b.Disabled)} în {State(c.Disabled)}";
            else if ((b.Issuer, b.Serial, b.Subject, b.EnrolledUtc, b.EnrolledBy) != (c.Issuer, c.Serial, c.Subject, c.EnrolledUtc, c.EnrolledBy)) yield return $"{who}: datele cardului {Card(c)}";
        }
        foreach (var b in was.Cards.Where(b => now.Cards.All(c => c.Sha256Thumbprint != b.Sha256Thumbprint))) yield return $"{who}: card scos ({Card(b)})";
    }

    private static string Role(AuthAccount a) => a.Role switch { AuthRole.Administrator => "administrator", AuthRole.Operator => "operator", var r => $"necunoscut ({(int)r})" };
    private static string State(bool disabled) => disabled ? "dezactivat" : "activ";
    private static string Card(CardBinding c) => "amprenta " + Cut(c.Sha256Thumbprint is { Length: > 16 } t ? t[..16] : c.Sha256Thumbprint);

    private static string Cut(string? text)
    {
        var line = new string([.. (text ?? "").Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? ' ' : c)]).Trim();
        return line.Length <= MostCharacters ? line : line[..MostCharacters] + "…";
    }
}
