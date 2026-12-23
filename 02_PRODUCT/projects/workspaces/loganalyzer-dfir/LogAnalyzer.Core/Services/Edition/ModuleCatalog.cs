using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Services.Connectivity;

namespace LogAnalyzer.Core.Services.Edition
{
    /// <summary>
    /// The product modules (plan 2026-11-04, docs/dfir/PLAN_PRODUS_PROFESIONAL_2026-11-04.md section 2) and the single source of truth for which page of the
    /// main window exists in which module. A page a module can NEVER have is not listed at all (it is not shown disabled); a page the module has but that
    /// cannot work right now (for example a network page while a network station runs isolated) stays listed and says why.
    /// The module follows the compile-time posture (decision 13): Insula = Standalone, Arhipelag = IsolatedNetwork, Continent = Internet.
    /// </summary>
    public static class ModuleCatalog
    {
        public const string ProductName = "LogAnalyzer DFIR";

        public static string ModuleName(StationPosture p) => p switch
        {
            StationPosture.Standalone => "Insula",
            StationPosture.IsolatedNetwork => "Arhipelag",
            _ => "Continent",
        };

        public static string Descriptor(StationPosture p) => p switch
        {
            StationPosture.Standalone => "Stație izolată",
            StationPosture.IsolatedNetwork => "Rețea izolată",
            _ => "Rețea conectată",
        };

        /// <summary>"Insula — Stație izolată": the module name always shown with its descriptor.</summary>
        public static string DisplayName(StationPosture p) => $"{ModuleName(p)} — {Descriptor(p)}";

        /// <summary>
        /// The mode badge of the main window. The runtime mode has two values (air-gapped or not); a not-air-gapped Arhipelag is on its closed LAN,
        /// never on the Internet (lab 2026-11-07: „Mod: conectat” on a closed network read as Internet access).
        /// </summary>
        public static string ModeBadge(StationPosture p, bool airGapped) =>
            p == StationPosture.Internet ? airGapped ? "Mod: funcțiile de rețea sunt oprite" : "Mod: conectat"
            : airGapped || p == StationPosture.Standalone ? "Mod: izolat (fără rețea)" : "Mod: rețea locală, fără Internet";

        /// <summary>
        /// Why the network functions are off and who turns them on (tester T11, 23.12.2026: a page announced by the analysis was hidden and nothing said why). One text for the quick
        /// jump (Ctrl+K), for the pages and for the mode badge. The rule is that of <see cref="EditionPolicyVerifier"/>: only a station policy signed by the vendor decides the mode;
        /// neither „Setări” nor the page „Politici” (Windows policies) can.
        /// </summary>
        public static string NetworkOffReason(StationPosture p) => p switch
        {
            StationPosture.Standalone => "Ediția Insula nu conține funcții de rețea.",
            StationPosture.IsolatedNetwork => "Funcțiile de rețea sunt oprite de politica stației, semnată de furnizor (fișierul LogAnalyzer.policy din folderul %ProgramData%\\LogAnalyzer). " +
                "Le pornește numai o politică nouă, semnată de furnizor: administratorul o pune în același folder și repornește aplicația.",
            _ => "Funcțiile de rețea sunt oprite. Le pornește numai o politică a stației, semnată de furnizor: administratorul cere furnizorului fișierul LogAnalyzer.policy, " +
                "îl pune în folderul %ProgramData%\\LogAnalyzer și repornește aplicația. Din „Setări” și din pagina „Politici” nu se pornesc.",
        };

        /// <summary>What the mode badge means, for its tooltip.</summary>
        public static string ModeExplanation(StationPosture p, bool airGapped) =>
            airGapped || p == StationPosture.Standalone ? NetworkOffReason(p)
            : p == StationPosture.IsolatedNetwork ? "Aplicația lucrează în rețeaua internă; ediția Arhipelag nu conține funcții care folosesc internetul."
            : "Funcțiile de rețea sunt pornite de politica stației, semnată de furnizor.";

        /// <summary>One sentence: what the module is for (sign-in screen).</summary>
        public static string Purpose(StationPosture p) => p switch
        {
            StationPosture.Standalone => "Control de conformitate și investigație pe un calculator izolat, fără nicio conexiune de rețea.",
            StationPosture.IsolatedNetwork => "Control de conformitate și investigație pe stațiile unei rețele închise, fără internet.",
            _ => "Control de conformitate și investigație pe stații conectate, cu interconectare aprobată.",
        };

        /// <summary>
        /// The notice shown before sign-in (plan R3, model: notice and consent). It states only what the application really does (sign-ins and actions go to its
        /// sealed audit). The unit's own approved wording, from its security officer, replaces it when the procedure profile carries one.
        /// </summary>
        public static string DefaultNotice(StationPosture p, bool classified = false) =>
            (classified && p != StationPosture.Internet ? "Acest sistem prelucrează informații clasificate. " : "Acest sistem este destinat activității de securitate a organizației. ") +
            "Accesul este permis numai persoanelor autorizate. Autentificările și acțiunile sunt înregistrate în jurnalul sigilat al aplicației și pot fi verificate la control.";

        /// <summary>
        /// One page of the main window: its tab, the modules that have it and whether it needs the network mode. Tab 8 is another page in another edition, never in another mode:
        /// local accounts and USB on the isolated station, Active Directory on a network.
        /// </summary>
        /// <param name="Capability">The licence capability (<see cref="LicenseFeatures"/>) the page needs; null = no requirement.</param>
        public sealed record PageEntry(string Key, int Tab, string Title, IReadOnlyList<StationPosture> Modules, bool NeedsNetworkMode, string? Capability = null)
        {
            /// <summary>The tab as the text the navigation command takes as its parameter.</summary>
            public string TabText => Tab.ToString(System.Globalization.CultureInfo.InvariantCulture);
            /// <summary>Name announced by a screen reader for the page item.</summary>
            public override string ToString() => Title;

            /// <summary>The glossary key whose technical name and explanation are the entry's tooltip (WP6a); null = no glossary term.</summary>
            public string? Term { get; init; }
        }

        /// <summary>One section of the „Avansat” menu with the pages it lists now.</summary>
        public sealed record MenuSection(string Name, IReadOnlyList<PageEntry> Pages)
        {
            /// <summary>Name announced by a screen reader for the section (evaluation 2026-11-05: the record text with the list type was announced).</summary>
            public override string ToString() => Name;
        }

        private static readonly StationPosture[] All = [StationPosture.Standalone, StationPosture.IsolatedNetwork, StationPosture.Internet];
        private static readonly StationPosture[] Networked = [StationPosture.IsolatedNetwork, StationPosture.Internet];
        private static readonly StationPosture[] Isolated = [StationPosture.Standalone];

        /// <summary>Every page of the main window, by tab (MainWindow.xaml TabControl order).</summary>
        public static IReadOnlyList<PageEntry> Pages { get; } =
        [
            new("0", 0, "Panou general", All, false),
            new("1", 1, "Jurnale Windows (EVTX)", All, false) { Term = "evtx" },
            new("2", 2, "Analiza registrului Windows", All, false),
            new("3", 3, "Amenințări și detecții", All, false),
            new("4", 4, "Cronologia evenimentelor", All, false),
            new("5", 5, "Analiza riscului", All, false),
            new("6", 6, "Firul atacului", All, false),
            // public actor profiles and indicator feeds come from outside: an isolated workstation never receives them
            new("7", 7, "Informații despre amenințări", Networked, false),
            new("8.local", 8, "Conturi locale și USB", Isolated, false),
            // T11-4: it reads the loaded logs, so it does not need the network mode; hidden with the network functions off, it left the findings announced after an import nowhere to be seen
            new("8.ad", 8, "Active Directory", Networked, false, Capability: LicenseFeatures.AuthAd),
            new("9", 9, "Istoricul probelor", All, false, Capability: LicenseFeatures.CaseLocal) { Term = "chain_of_custody" },
            new("10", 10, "Tehnici de atac (MITRE ATT&CK)", All, false),
            new("11", 11, "Monitorizare în timp real", Networked, true, Capability: LicenseFeatures.CollectLan),
            // the collection script is not in the isolated edition: a page that could only say so is not listed there (its two other actions are on page 9)
            new("12", 12, "Colectare date", Networked, false, Capability: LicenseFeatures.CaseLocal),
            // isolating a process acts on hosts of the network; the isolated workstation edition has no response actions (EditionFeature.HostResponse)
            new("13", 13, "Izolare procese suspecte", Networked, false, Capability: LicenseFeatures.ResponseHost),
            new("14", 14, "Control stație", All, false, Capability: LicenseFeatures.ControlStation),
            new("15", 15, "Investigație domeniu și e-mail", Networked, true, Capability: LicenseFeatures.CollectLan),
            new("16", 16, "Investigație completă (caz)", All, false, Capability: LicenseFeatures.CaseLocal),
            new("17", 17, "Politici", All, false),
            new("18", 18, "Profil de proceduri", All, false),
            new("19", 19, "Monitor dispozitive", All, false, Capability: LicenseFeatures.ControlStation),
            new("20", 20, "Registru utilizatori", All, false, Capability: LicenseFeatures.Registers),
            new("21", 21, "Autentificare și conturi", All, false),
            new("22", 22, "Acasă", All, false),
            new("23", 23, "Registrul de transferuri", All, false, Capability: LicenseFeatures.Registers),
            new("24", 24, "Setări", All, false),
            // T6-21: on a network, tab 8 is Active Directory; a closed network without a domain needs the local accounts page too
            new("25", 25, "Conturi locale și USB", Networked, false),
        ];

        /// <summary>
        /// What each page is for, as its subtitle says it, and the other words people look for it with: the search and the quick jump (Ctrl+K) find a page by them too, not only by its title
        /// („custodie” gave „Nimic găsit” although „Istoricul probelor” is the chain of custody). By page key. Only words: which page is listed is decided as for the menu.
        /// </summary>
        private static readonly Dictionary<string, (string About, string Words)> FoundBy = new(StringComparer.Ordinal)
        {
            ["0"] = ("Situația analizei: evenimente, alerte și artefacte încărcate.", "statistici, rezumat, încarcă jurnale, import"),
            ["1"] = ("Evenimentele din jurnalele Windows încărcate, cu filtrare și detaliile fiecărui eveniment.", "loguri, log, event viewer, securitate"),
            ["2"] = ("Cheile din fișierele de registru încărcate sau din cazul deschis (programe pornite automat, dispozitive USB, activitate recentă).", "registry, regedit, persistență, stick"),
            ["3"] = ("Alerte și testarea regulilor Sigma, YARA și IOC pe datele analizate.", "alarme, viruși, malware, indicatori"),
            ["4"] = ("Toate evenimentele în ordinea timpului, cu filtre.", "timeline, istoric, oră"),
            ["5"] = ("Scorul de risc al datelor analizate și punctele din care este făcut.", "punctaj, gravitate"),
            ["6"] = ("Alertele legate între ele, pas cu pas.", "scenariu, lanțul atacului, incident"),
            ["7"] = ("Grupuri pentru care sunt raportate public tehnici din alertele de acum.", "actori, atacatori, threat intelligence, atribuire"),
            ["8.local"] = ("Sesiunile, conturile locale, mediile USB și programele rulate, din jurnalele încărcate.", "stick, stickuri, utilizatori, administratori, ore de lucru, blocări de ecran"),
            ["8.ad"] = ("Indicii din jurnalele controlerului de domeniu, ale serverului de fișiere și ale serverului DNS.", "domeniu, conturi, utilizatori, grupuri, parole, Kerberos, raport"),
            ["9"] = ("Lanțul de custodie al cazului deschis: cine a avut fiecare probă, când și ce s-a făcut cu ea.", "predare, primire, amprentă, sigiliu"),
            ["10"] = ("Numărul de alerte pentru fiecare tehnică de atac.", "tactici, matrice"),
            ["11"] = ("Evenimentele de securitate ale stației, citite pe măsură ce apar, cu alertele generate din ele.", "live, supraveghere"),
            ["12"] = ("Colectare cu scriptul de audit al aplicației: doar citire pe acest calculator.", "adună, probe, culegere"),
            ["13"] = ("Taie accesul la rețea doar programului suspect, îl scanează și păstrează totul în incident.", "carantină, blocare, oprește, firewall"),
            ["14"] = ("Conturi, politici, autentificări, suporturi USB, rețele și programe instalate; aplicația doar citește.", "raport, proces-verbal, neconformități, stick, stickuri, parole, verificare, audit, conformitate"),
            ["15"] = ("Utilizatorii și e-mailul domeniului, pentru o investigație.", "mail, poștă, phishing, mesaje"),
            ["16"] = ("Colectează sau importă probele, construiește cronologia și reconstituie lanțul incidentului, într-un caz.", "raport, constatări, dosar, incident, anchetă, stick, conturi, custodie, probe"),
            ["17"] = ("Importați, aprobați și aplicați politici de securitate Windows, cu verificare după aplicare.", "GPO, reguli de grup, parole, configurare"),
            ["18"] = ("Procedurile după care se judecă stația.", "cerințe, norme, reguli interne, perioada de control"),
            ["19"] = ("Dispozitivele externe conectate la stație: stick USB, card, disc extern, telefon, imprimantă.", "stickuri, medii, suporturi, CD, DVD"),
            ["20"] = ("Persoanele cu acces la stație și autorizațiile lor.", "conturi, persoane, certificat, nivel de acces"),
            ["21"] = ("Conturile aplicației și cardurile înregistrate.", "parolă, parole, login, PIN, smart card, utilizatori, roluri, administrator"),
            ["22"] = ("Pagina de pornire, cu ce aveți de făcut.", "start, început, ajutor"),
            ["23"] = ("Transferurile de date pe medii de stocare.", "stick, stickuri, USB, copiere, CD, DVD, raport"),
            ["24"] = ("Toate opțiunile aplicației, fiecare cu valoarea de acum.", "licență, reînnoire, versiune, semnătură, rapoarte, siglă, asistență, suport, scurtături, afișare, mărime text, bază de date, preferințe"),
            ["25"] = ("Sesiunile, conturile locale, mediile USB și programele rulate, din jurnalele încărcate.", "stick, stickuri, utilizatori, administratori, ore de lucru, blocări de ecran"),
        };

        /// <summary>What a page is for and its other words. The title tells apart the two pages of tab 8.</summary>
        public static (string About, string Words) FoundByWords(int tab, string title) =>
            Pages.Where(p => p.Tab == tab).OrderByDescending(p => p.Title == title).FirstOrDefault() is { } page && FoundBy.TryGetValue(page.Key, out var words) ? words : ("", "");

        /// <summary>
        /// The „Avansat” menu layout, the single source of the sections and of the order inside them (the flow of a case). Page keys are those of <see cref="Pages"/>.
        /// Acasă (22) is not in it: it is the fixed first entry of the sidebar.
        /// </summary>
        private static readonly (string Section, string[] Keys)[] MenuLayout =
        [
            ("Examinare", ["0", "4", "1", "2", "3", "5", "6", "10", "8.local", "25"]),
            ("Probe și colectare", ["16", "12", "9"]),
            ("Control stație", ["14", "19"]),
            ("Registre", ["23", "20"]),
            ("Rețea și domeniu", ["8.ad", "11", "13", "15"]),
            ("Amenințări", ["7"]),
            ("Administrare", ["24", "17", "18", "21"]),
        ];

        /// <summary>The section names of the „Avansat” menu, in order.</summary>
        public static IEnumerable<string> MenuSectionNames => MenuLayout.Select(l => l.Section);

        /// <summary>The section of the „Avansat” menu a page key belongs to, or null (Acasă).</summary>
        public static string? SectionOf(string key) => MenuLayout.FirstOrDefault(l => l.Keys.Contains(key)).Section;

        /// <summary>
        /// The „Avansat” menu for a module and mode: the non-empty sections in order, each with the pages that are listed (<see cref="IsListed"/>) and are not
        /// already main pages of the role (<paramref name="roleMainTabs"/>). A section without pages is left out.
        /// </summary>
        public static IReadOnlyList<MenuSection> Menu(StationPosture module, AppMode mode, IReadOnlyList<int> roleMainTabs) =>
            Menu(module, mode, roleMainTabs, f => LicenseFeatures.DefaultFor(module).Contains(f));

        /// <summary>
        /// Same menu, but a page whose licence capability (<see cref="PageEntry.Capability"/>) <paramref name="has"/> denies is left out, as a page the module does not have.
        /// </summary>
        public static IReadOnlyList<MenuSection> Menu(StationPosture module, AppMode mode, IReadOnlyList<int> roleMainTabs, Func<string, bool> has)
        {
            var sections = new List<MenuSection>();
            foreach (var (name, keys) in MenuLayout)
            {
                var pages = keys.Select(Find).OfType<PageEntry>().Where(p => IsListed(p, module, mode) && IsLicensed(p, has) && !roleMainTabs.Contains(p.Tab)).ToList();
                if (pages.Count > 0) sections.Add(new MenuSection(name, pages));
            }
            return sections;
        }

        /// <summary>The licence grants the capability the page needs (a page without a requirement is always licensed).</summary>
        public static bool IsLicensed(PageEntry page, Func<string, bool> has) => page.Capability is null || has(page.Capability);

        /// <summary>
        /// The licence lets the tab open: true when some page of the tab needs no capability or has its capability granted; a tab no page declares is not decided here.
        /// </summary>
        public static bool IsTabLicensed(int tab, Func<string, bool> has)
        {
            var pages = Pages.Where(p => p.Tab == tab).ToList();
            return pages.Count == 0 || pages.Any(p => IsLicensed(p, has));
        }

        /// <summary>The tab may be opened in this module with these rights: the module has a page for it and the licence allows it. A tab outside the catalogue is not decided here.</summary>
        public static bool CanOpenTab(int tab, StationPosture module, Func<string, bool> has) =>
            !Pages.Any(p => p.Tab == tab) || Pages.Any(p => p.Tab == tab && Exists(p, module) && IsLicensed(p, has));

        /// <summary>
        /// Review of R2b: an Arhipelag / Continent licence without auth.ad cannot open tab 8 through the local accounts page of the isolated station. The mode does not decide
        /// which page a tab shows (T11-4), so it changes nothing here; a page that needs the network functions says itself that they are off.
        /// </summary>
        public static bool CanOpenTab(int tab, StationPosture module, Func<string, bool> has, AppMode mode) => CanOpenTab(tab, module, has);

        public static PageEntry? Find(string key) => Pages.FirstOrDefault(p => p.Key == key);

        /// <summary>The module can have the page at all (otherwise it is never shown, not even disabled).</summary>
        public static bool Exists(PageEntry page, StationPosture module) => page.Modules.Contains(module);

        /// <summary>
        /// The page is listed in the menu now: it exists in the module and does not wait for network functions that are off (the menu has no room for a reason; the quick jump
        /// finds such a page and says it, <see cref="OffPages"/>).
        /// </summary>
        public static bool IsListed(PageEntry page, StationPosture module, AppMode mode) =>
            Exists(page, module) && UnavailableReason(page, module, mode).Length == 0;

        /// <summary>Why a page of the module cannot work right now, or empty.</summary>
        public static string UnavailableReason(PageEntry page, StationPosture module, AppMode mode) =>
            page.NeedsNetworkMode && mode == AppMode.AirGapped ? NetworkOffReason(module) : "";

        /// <summary>The pages the module and the licence have but the menu does not list now, in the order of the menu, each with the reason.</summary>
        public static IReadOnlyList<(PageEntry Page, string Reason)> OffPages(StationPosture module, AppMode mode, Func<string, bool> has) =>
            MenuLayout.SelectMany(l => l.Keys).Select(Find).OfType<PageEntry>().Where(p => Exists(p, module) && IsLicensed(p, has))
                .Select(p => (Page: p, Reason: UnavailableReason(p, module, mode))).Where(p => p.Reason.Length > 0).ToList();

        /// <summary>A tab some page of the module can show (used to keep hidden pages out of reach through shortcuts).</summary>
        public static bool TabExists(int tab, StationPosture module) => Pages.Any(p => p.Tab == tab && Exists(p, module));
    }
}
