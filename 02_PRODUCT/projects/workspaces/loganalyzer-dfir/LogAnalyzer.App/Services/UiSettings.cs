using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The page the application opens on after sign-in.</summary>
    public enum StartPage { Home, StationControl, Investigation, LastUsed }

    /// <summary>
    /// The display choices of one Windows user (page „Setări”). Conveniences only: they give no right, change no protection and are never evidence.
    /// </summary>
    public sealed record UiSettings
    {
        public const int NormalScale = 100;

        /// <summary>The sizes the pages were checked with; no other value is ever applied.</summary>
        public static IReadOnlyList<int> Scales { get; } = [NormalScale, 115, 130];

        public int TextScale { get; init; } = NormalScale;
        public StartPage StartPage { get; init; } = StartPage.Home;
        /// <summary>The last page that was open; written only while „ultima pagină folosită” is chosen.</summary>
        public int? LastTab { get; init; }
        /// <summary>„Ora din tabele”; a file written before this choice existed means the Romanian clock.</summary>
        public ClockChoice Clock { get; init; } = ClockChoice.Romania;

        /// <summary>1, 1.15 or 1.3: what the content of the pages is multiplied by.</summary>
        public double ScaleFactor => (Scales.Contains(TextScale) ? TextScale : NormalScale) / 100.0;

        /// <summary>Null for anything the application would not have written itself: broken JSON, a missing field, a size or a page that does not exist.</summary>
        internal static UiSettings? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("textScale", out var scale) || scale.ValueKind != JsonValueKind.Number || !scale.TryGetInt32(out var size) || !Scales.Contains(size)
                    || !root.TryGetProperty("startPage", out var page) || page.ValueKind != JsonValueKind.String
                    || !Names.TryGetValue(page.GetString() ?? "", out var start)) return null;
                int? last = null;
                if (root.TryGetProperty("lastTab", out var tab) && tab.ValueKind != JsonValueKind.Null)
                {
                    if (tab.ValueKind != JsonValueKind.Number || !tab.TryGetInt32(out var t) || ModuleCatalog.Pages.All(p => p.Tab != t)) return null;
                    last = t;
                }
                var clock = ClockChoice.Romania;
                if (root.TryGetProperty("clock", out var zone))
                {
                    var name = zone.ValueKind == JsonValueKind.String ? zone.GetString() : null;
                    if (name == nameof(ClockChoice.Utc)) clock = ClockChoice.Utc;
                    else if (name != nameof(ClockChoice.Romania)) return null;
                }
                return new UiSettings { TextScale = size, StartPage = start, LastTab = last, Clock = clock };
            }
            catch (JsonException) { return null; }
        }

        internal string ToJson() => JsonSerializer.Serialize(new { textScale = TextScale, startPage = StartPage.ToString(), lastTab = LastTab, clock = Clock.ToString() });

        /// <summary>Exact names only: <see cref="Enum.TryParse{T}(string, out T)"/> would also take a number that is no page.</summary>
        private static readonly Dictionary<string, StartPage> Names = Enum.GetValues<StartPage>().ToDictionary(p => p.ToString(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The file with the display choices, in the profile of the Windows user. A file that is there but cannot be used gives the usual look, the reason is kept
    /// for the page to say, and the file is never written over until the person asks for it (<see cref="ReplaceDamaged"/> keeps a copy).
    /// </summary>
    public sealed class UiSettingsStore
    {
        private readonly SaveGuard _guard = new();

        public UiSettingsStore(string? path = null) { FilePath = path ?? DefaultPath; Load(); }

        /// <summary>Not a .json name: those of this folder belong to the language level of each account.</summary>
        public static string DefaultPath => Path.Combine(LanguagePreferences.DefaultDirectory(), "display.settings");

        public string FilePath { get; }

        /// <summary>What is applied in this session.</summary>
        public UiSettings Current { get; private set; } = new();

        /// <summary>Why the file that is there was not used or could not be written; "" = nothing to say.</summary>
        public string Problem { get; private set; } = "";

        /// <summary>The content of the file is not one the application wrote: it can be replaced, with a copy kept.</summary>
        public bool IsDamaged => Problem == ReadFailure.Damaged;

        /// <summary>The choices or the state of the file may be different: the page and the size of the text read them again.</summary>
        public event Action? Changed;

        private string? Read(out UiSettings? value)
        {
            UiSettings? read = null;
            var problem = SaveGuard.Problem(FilePath, json => (read = UiSettings.Parse(json)) is not null);
            value = problem is null ? read : null;
            return problem;
        }

        public void Load()
        {
            Problem = Read(out var read) ?? "";
            _guard.Loaded(FilePath, Problem.Length == 0);
            Current = read ?? new UiSettings();
            Changed?.Invoke();
        }

        /// <summary>
        /// Applies one change now and writes it. The file is read again first, so a second window of the same user loses nothing. False = the change holds only
        /// until the application is closed; <see cref="Problem"/> says why.
        /// </summary>
        public bool Update(Func<UiSettings, UiSettings> change)
        {
            var problem = Read(out var stored);
            Current = change(problem is null ? stored ?? Current : Current);
            if (problem is not null) Problem = problem;
            var written = problem is null && Write();
            Changed?.Invoke();
            return written;
        }

        private bool Write()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var temporary = FilePath + ".tmp";
                File.WriteAllText(temporary, Current.ToJson());
                File.Move(temporary, FilePath, overwrite: true);
                _guard.Loaded(FilePath, true);
                Problem = "";
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem = "fișierul nu poate fi scris: " + ErrorText.Of(ex);
                return false;
            }
        }

        /// <summary>
        /// „Înlocuiește fișierul deteriorat”: the damaged file is copied beside itself, then what is applied now is written. Returns the sentence for the page.
        /// </summary>
        public string ReplaceDamaged()
        {
            var problem = Read(out _);
            if (problem is null) { Load(); return "Fișierul poate fi citit din nou; s-au aplicat alegerile din el."; }
            if (problem != ReadFailure.Damaged) { Problem = problem; Changed?.Invoke(); return $"Nu s-a înlocuit nimic: {problem}."; }
            // the first call of the guard only asks for the confirmation that the button of the page already is
            _guard.Refusal(FilePath, problem, out _);
            if (_guard.Refusal(FilePath, problem, out var kept) is { } refused) return refused;
            var written = Write();
            Changed?.Invoke();
            return written ? "Fișierul a fost înlocuit cu alegerile de pe ecran." + kept : $"Nu s-a înlocuit fișierul: {Problem}." + kept;
        }
    }

    /// <summary>Which page opens after sign-in: the chosen one when this edition, this licence and this level have it, otherwise „Acasă”.</summary>
    public static class StartPages
    {
        public static int TabOf(UiSettings s) => s.StartPage switch
        {
            StartPage.StationControl => RoleProfiles.TabStationControl,
            StartPage.Investigation => RoleProfiles.TabInvestigation,
            StartPage.LastUsed => s.LastTab ?? RoleProfiles.TabHome,
            _ => RoleProfiles.TabHome,
        };

        /// <summary>The choice is shown on „Setări”: „Acasă” and „Ultima pagină folosită” always, a page only when it can be opened here.</summary>
        public static bool IsOffered(StartPage page, Func<int, bool> canOpen) => page is StartPage.Home or StartPage.LastUsed || canOpen(TabOf(new UiSettings { StartPage = page }));

        public static int Resolve(UiSettings s, Func<int, bool> canOpen) => TabOf(s) is var tab && tab != RoleProfiles.TabHome && canOpen(tab) ? tab : RoleProfiles.TabHome;

        /// <summary>What „Setări” says when the page chosen earlier cannot be opened here; "" = nothing to say.</summary>
        public static string Note(UiSettings s, Func<int, bool> canOpen)
        {
            var tab = TabOf(s);
            if (tab == RoleProfiles.TabHome || canOpen(tab)) return "";
            var title = ModuleCatalog.Pages.FirstOrDefault(p => p.Tab == tab)?.Title ?? "aleasă";
            return $"Pagina „{title}” nu se poate deschide la pornire (nu există în această ediție, nu este în licență sau nu se vede la nivelul Simplu); aplicația pornește cu „Acasă”.";
        }
    }

    /// <summary>
    /// Who may change a security option of „Setări”. The services behind the options check the right again (<see cref="AuthService"/>, <see cref="LicenseGate"/>);
    /// this only decides what the page shows and what it says.
    /// </summary>
    public static class SettingsRights
    {
        public const string AdministratorOnly = "Le poate schimba numai administratorul global autentificat. Aici vedeți valorile care se aplică acum.";

        /// <summary>Why the signed-in person may not change the security options; null = may.</summary>
        public static string? SecurityRefusal() =>
            !OperatorIdentity.MayEditAdministration ? AdministratorOnly : LicenseGate.ReadOnlyBanner is { } banner ? banner + ". Valorile se pot citi, nu se pot schimba." : null;
    }
}
