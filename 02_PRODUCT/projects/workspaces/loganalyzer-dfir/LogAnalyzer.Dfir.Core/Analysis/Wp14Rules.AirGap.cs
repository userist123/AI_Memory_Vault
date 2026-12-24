using System.Net;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

public static partial class Wp14Rules
{
    private const string UnknownWho = "necunoscut: evenimentul nu conține contul";
    private const string UnknownDirection = "necunoscută: evenimentul arată conectivitatea, nu transferul de date";

    /// <summary>
    /// Whether the procedure profile (owner decision 19) approves this connectivity: a destination in the authorised list (name, address, CIDR, trailing
    /// wildcard) or an approved transfer channel whose medium names this kind of channel. Without the zones section, nothing is approved:
    /// "conectivitate observată, necesită explicație".
    /// </summary>
    internal static (AirGapAuthorization Auth, string Basis) Authorize(Ctx c, IEnumerable<string> destinations, IReadOnlyList<string> channelKeywords)
    {
        // Owner directive 2026-10-16: on a Standalone station no network, no wireless link and no transfer channel is ever authorised; the profile cannot approve one.
        if (c.Standalone)
            return (AirGapAuthorization.NotAuthorized, StandaloneNoApproval);
        var p = c.Profile;
        if (p is null || (p.NetworkDestinations.Count == 0 && p.TransferChannels.Count == 0))
            return (AirGapAuthorization.Undefined, "profilul de proceduri nu definește destinații autorizate sau canale de transfer: conectivitate observată, necesită explicație");
        foreach (var dest in destinations.Where(x => x.Length > 0))
            foreach (var row in p.NetworkDestinations)
                if (DestinationMatches(row.Address, dest))
                    return (AirGapAuthorization.Authorized, $"destinația „{dest}” corespunde intrării „{row.Address}” din lista de destinații autorizate (zona {(row.Zone.Length > 0 ? row.Zone : "nespecificată")})");
        foreach (var ch in p.TransferChannels)
            if (channelKeywords.Any(k => ch.Medium.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return (AirGapAuthorization.Authorized, $"canalul de transfer aprobat „{ch.Name}” ({ch.FromZone} → {ch.ToZone}, suport: {ch.Medium})");
        return (AirGapAuthorization.NotAuthorized, "nicio destinație autorizată și niciun canal de transfer aprobat din profil nu corespunde acestei conectivități");
    }

    private static bool DestinationMatches(string pattern, string value)
    {
        pattern = pattern.Trim(); value = value.Trim();
        if (pattern.Length == 0 || value.Length == 0) return false;
        if (pattern.Equals(value, StringComparison.OrdinalIgnoreCase)) return true;
        if (pattern.EndsWith('*') && value.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)) return true;
        return pattern.Contains('/') && IPNetwork.TryParse(pattern, out var net) && IPAddress.TryParse(value, out var ip) && net.Contains(ip);
    }

    private static string WhoOf(IEnumerable<TimelineEvent> events)
    {
        var users = events.Select(e => e.User).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return users.Count > 0 ? string.Join(", ", users) : UnknownWho;
    }

    private static Severity NetSeverity(Ctx c, AirGapAuthorization auth, Severity classified) => auth == AirGapAuthorization.Authorized ? Severity.Info : Sev(c, classified);

    internal const string StandaloneNoApproval = "postura de stație izolată: nicio rețea și nicio legătură fără fir nu este autorizată pe o stație autonomă după instalarea aplicației; profilul de proceduri nu poate aproba conectări (directiva proprietarului 2026-10-16)";

    /// <summary>On a Standalone station with a known installation date: the records before it (history, DE VERIFICAT) and the rest (NECONFORM). Otherwise everything is "after".</summary>
    private static (List<TimelineEvent> Before, List<TimelineEvent> After) SplitAtInstall(Ctx c, List<TimelineEvent> items)
    {
        if (!c.Standalone || c.AppInstalledUtc is not { } inst) return ([], items);
        var before = items.Where(e => T(e) is { } t && t < inst).ToList();
        return (before, items.Where(e => !before.Contains(e)).ToList());
    }

    /// <summary>The sentence a Standalone NECONFORM finding states about the installation date.</summary>
    private static string StandaloneVerdict(Ctx c) => c.AppInstalledUtc is { } inst
        ? $" NECONFORM: în postura de stație izolată stația nu trebuie conectată la nicio rețea după instalarea aplicației ({Time(inst)}; {c.AppInstallBasis})."
        : $" NECONFORM: în postura de stație izolată stația nu trebuie conectată la nicio rețea; data instalării aplicației nu este cunoscută ({c.AppInstallBasis}), deci nicio conectare nu poate fi pusă înaintea ei.";

    /// <summary>Standalone records from before the installation of the application: station history, DE VERIFICAT, never NECONFORM.</summary>
    private static Finding NetworkHistory(Ctx c, string kind, string key, List<TimelineEvent> items, string subcategory, string channel, string extra = "")
    {
        var inst = c.AppInstalledUtc!.Value;
        var desc = $"DE VERIFICAT (istoric): {kind} „{key}” a fost observată de {LogAnalyzer.Dfir.Language.RoText.Times(items.Count)} ({LogAnalyzer.Dfir.Language.CaseClock.Span(T(items[0]), T(items[^1]))}), " +
                   $"înainte de instalarea aplicației ({Time(inst)}; {c.AppInstallBasis}). Este istoricul stației dinaintea punerii ei în funcțiune ca stație izolată, nu o încălcare a posturii; " +
                   "verificați că stația a fost pregătită (reinstalată sau curățată) înainte de izolare și că nimic din acea perioadă nu a rămas pe ea." + extra;
        return Net(c, "AIRGAP-NETWORK-HISTORY", $"Istoric dinaintea instalării aplicației (DE VERIFICAT): {kind} „{key}”", Sev(c, Severity.Low), subcategory, channel,
            AirGapAuthorization.Undefined, "conectare dinaintea instalării aplicației: istoric al stației, de verificat (nu se judecă după postura de stație izolată)",
            $"{kind} „{key}” înainte de instalarea aplicației ({items.Count}×)", items, $"{kind} „{key}”", key, desc,
            $"Înregistrări de conectare pe o stație izolată cu ora înaintea primului rând al jurnalului de audit al aplicației ({Time(inst)}).", []);
    }

    private static Finding Net(Ctx c, string ruleId, string title, Severity sev, string subcategory, string channel, AirGapAuthorization auth, string basis, string observed, List<TimelineEvent> evs,
        string obj, string destination, string description, string reason, string[] alternatives, NetEvidence? extra = null, string plain = "", string mitre = "T1599")
    {
        var times = evs.Select(T).Where(t => t is not null).Select(t => t!.Value).OrderBy(t => t).ToList();
        var refs = evs.Take(20).Select(e => Ref(e, $"{e.EventId} {e.Summary}".Trim())).ToList();
        if (extra is not null)
            refs.AddRange(extra.Refs.Where(e => !evs.Contains(e)).Distinct().Take(15).Select(e => Ref(e, $"{(e.Source.StartsWith("EventLog:", StringComparison.Ordinal) ? e.Source[9..] + " " + e.EventId : e.Source)}: {e.Summary}".Trim())));
        return new Finding
        {
            FindingId = c.NextId(), RuleId = ruleId, Title = title, Severity = sev, Category = Category, Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = mitre,
            FirstSeenUtc = times.Count > 0 ? times[0] : null, LastSeenUtc = times.Count > 0 ? times[^1] : null, User = WhoOf(evs) == UnknownWho ? "" : WhoOf(evs),
            Description = description, ClassificationReason = reason, SemanticType = SemanticType.Observation, PlainWhat = plain,
            SupportingEvidence = refs,
            MissingEvidence = extra is null ? [] : [.. extra.Missing, .. RuleContracts.For(ruleId)?.MissingEvidence ?? []],
            AlternativeExplanations = [.. alternatives],
            AirGap = new AirGapDetail(subcategory, channel, auth, basis, observed, times.Count > 0 ? times[0] : null, WhoOf(evs), obj, c.CaseClassText,
                "nu se aplică (nu este un suport registrat)", UnknownDirection, destination, evs.Take(5).Select(e => $"{e.Source} {e.EventId} {e.Locator}".Trim()).ToList()),
        };
    }

    /// <summary>AIRGAP-* rules; only for a case whose scope network category is AirGappedNetwork or StandalonePc.</summary>
    private static void AirGap(Ctx c, List<Finding> o)
    {
        if (!c.AirGapScope) return;
        AppInstallIntegrity(c, o);
        NetworkConnected(c, o);
        Wifi(c, o);
        Bluetooth(c, o);
        PortableDevices(c, o);
        Dhcp(c, o);
        NicAdded(c, o);
    }

    // ---- the installation date itself (review of PR #288): a re-initialised or contradicted audit chain is NECONFORM on a Standalone station ----

    private static void AppInstallIntegrity(Ctx c, List<Finding> o)
    {
        // Review of PR #290: what weakens the date without proving a lost history is DE VERIFICAT, in its own finding.
        if (c.Standalone && c.AppInstallToVerify.Count > 0)
            o.Add(Plain(c, "AIRGAP-APP-INSTALL-UNCONFIRMED", "DE VERIFICAT: data instalării aplicației nu este confirmată de toate urmele", Sev(c, Severity.Low), c.FindingCategory,
                c.AppInstalledUtc, null, "necunoscut: urmele nu arată cine a instalat aplicația",
                "DE VERIFICAT: " + string.Join("; ", c.AppInstallToVerify) + ". " +
                (c.AppInstalledUtc is { } d0 ? $"Se folosește data cea mai veche găsită ({Time(d0)}), astfel încât nicio conectare să nu fie mutată în istoric." : "Data instalării este necunoscută, deci orice conectare este NECONFORMĂ.") +
                $" Temei: {c.AppInstallBasis}.",
                "Primul rând al jurnalului de audit al aplicației comparat cu urmele aplicației (fișiere, Amcache, Prefetch, Security 4688), pe o stație izolată.",
                ["Aplicația a fost copiată pe stație (sau pregătită) cu mult înainte de prima configurare."],
                [FactRef(c, "app_install", "data instalării aplicației și urmele ei")], "", SemanticType.Inference));
        if (!c.Standalone || c.AppInstallViolations.Count == 0) return;
        var desc = "NECONFORM: data instalării aplicației, granița după care stația izolată nu are voie să fie conectată, nu este de încredere: " + string.Join("; ", c.AppInstallViolations) + ". " +
                   (c.AppInstalledUtc is { } d ? $"Se folosește data cea mai veche găsită ({Time(d)}), astfel încât nicio conectare să nu fie mutată în istoric." : "Data instalării este necunoscută, deci orice conectare este NECONFORMĂ.") +
                   $" Temei: {c.AppInstallBasis}.";
        o.Add(Plain(c, "AIRGAP-APP-INSTALL-INTEGRITY", "NECONFORM: jurnalul aplicației a fost reinițializat sau nu se potrivește cu instalarea", Sev(c, Severity.High), c.FindingCategory,
            c.AppInstalledUtc, null, "necunoscut: jurnalul nu arată cine a reinițializat magazinul", desc,
            "Lanțul de audit al aplicației (primul rând, reinițializări) comparat cu celelalte urme ale aplicației pe stație, pe o stație izolată.",
            ["Ceasul stației era greșit la prima pornire a aplicației (atunci data primului rând este greșită, nu jurnalul)."],
            [FactRef(c, "app_install", "data instalării aplicației și reinițializările jurnalului de audit")], "T1070", SemanticType.Observation));
    }

    // ---- network profile connected (NetworkProfile 10000, with 10001 for the duration) ----

    private static void NetworkConnected(Ctx c, List<Finding> o)
    {
        var ignored = c.Data.Network.IgnoredNetworkNamePrefixes;
        var ups = c.Events.Where(e => Ev(e, "Microsoft-Windows-NetworkProfile/Operational", 10000) && F(e, "Name") is { Length: > 0 } n && !ignored.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(e => F(e, "Name"), StringComparer.OrdinalIgnoreCase);
        var downs = c.Events.Where(e => Ev(e, "Microsoft-Windows-NetworkProfile/Operational", 10001)).ToList();
        foreach (var g in ups)
        {
            var (before, items) = SplitAtInstall(c, g.OrderBy(e => T(e)).ToList());
            if (before.Count > 0)
            {
                var hist = GatherNetworkEvidence(c, g.Key, before);
                var h = NetworkHistory(c, "rețeaua", g.Key, before, "NETWORK INTERFACE", "NetworkProfile/Operational 10000", " " + string.Join(" ", hist.Known.Where(k => !k.StartsWith("Aprobare:", StringComparison.Ordinal))));
                h.MissingEvidence.AddRange(hist.Missing.Where(m => !h.MissingEvidence.Contains(m)));
                o.Add(h);
            }
            if (items.Count == 0) continue;
            var (auth, basis) = Authorize(c, [g.Key], c.Data.Network.NetworkKeywords);
            var ev = GatherNetworkEvidence(c, g.Key, items);
            var where = c.Standalone ? "o stație izolată (autonomă)" : "un sistem izolat de rețea";
            var desc = $"Profilul de rețea „{g.Key}” a fost conectat de {LogAnalyzer.Dfir.Language.RoText.Times(items.Count)} ({LogAnalyzer.Dfir.Language.CaseClock.Span(T(items[0]), T(items[^1]))}) pe {where}." +
                       (c.Standalone ? StandaloneVerdict(c) : auth == AirGapAuthorization.Authorized ? $" Autorizat: {basis}." : $" Conectivitate observată, necesită explicație: {basis}.") +
                       (ev.Known.Count > 0 ? " " + string.Join(" ", ev.Known) : "");
            o.Add(Net(c, "AIRGAP-NETWORK-CONNECTED", c.Standalone ? $"NECONFORM: conectare la rețea pe o stație izolată: {g.Key}" : $"Conectare la rețea pe un sistem izolat: {g.Key}",
                NetSeverity(c, auth, Severity.High), "NETWORK INTERFACE", "NetworkProfile/Operational 10000", auth, basis,
                $"conectare la profilul de rețea „{g.Key}” ({items.Count}×)", items, $"rețea „{g.Key}”", g.Key, desc,
                "Evenimente NetworkProfile 10000 (rețea conectată) pe un sistem a cărui categorie de rețea din domeniul cazului este izolat de rețea sau autonom" +
                (c.Standalone ? "; în postura de stație izolată orice conectare după instalarea aplicației este NECONFORMĂ." : "."),
                // The alternatives below are about an approved network; on a Standalone station no network is approved, so they do not apply there.
                c.Standalone ? [] : ["Sistemul poate fi legat temporar la o rețea aprobată de procedură (mentenanță, transfer autorizat) neînregistrată în profil.", "Evenimentul 10000 apare și pentru rețele fără acces în afară (rețea locală, adaptor virtual)."],
                ev, plain: (c.Standalone ? "Calculatorul autonom, care nu trebuia conectat la nicio rețea, a fost conectat la rețeaua " : "Calculatorul izolat a fost conectat la rețeaua ") +
                            PlainPhrases.Q(g.Key) + (items.Count > 1 ? $" ({PlainPhrases.Times(items.Count)})" : "")));
        }
    }

    // ---- Wi-Fi: WLAN-AutoConfig 8001 / 11001 / 11005 = associated; 11000-11005 other = attempts (counted, not reported alone) ----

    private static void Wifi(Ctx c, List<Finding> o)
    {
        const string Ch = "Microsoft-Windows-WLAN-AutoConfig/Operational";
        var all = c.Events.Where(e => Ev(e, Ch, 8000, 8001, 8003, 11000, 11001, 11002, 11003, 11004, 11005)).ToList();
        var groups = all.Where(e => Ev(e, Ch, 8001, 11001, 11005)).GroupBy(e => F(e, "SSID", "Name"), StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0);
        foreach (var g in groups)
        {
            var (before, items) = SplitAtInstall(c, g.OrderBy(e => T(e)).ToList());
            if (before.Count > 0) o.Add(NetworkHistory(c, "rețeaua Wi-Fi", g.Key, before, "WIRELESS", "WLAN-AutoConfig/Operational " + string.Join("/", before.Select(e => e.EventId).Distinct())));
            if (items.Count == 0) continue;
            var attempts = all.Count(e => Ev(e, Ch, 11000, 11002, 11003, 11004) && F(e, "SSID", "Name").Equals(g.Key, StringComparison.OrdinalIgnoreCase));
            var (auth, basis) = Authorize(c, [g.Key], c.Data.Network.WifiKeywords);
            var desc = $"Asociere Wi-Fi la „{g.Key}” ({string.Join(", ", items.Select(e => e.EventId).Distinct())}; {LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "eveniment", "evenimente")}, {attempts} încercări/etape asociate) {LogAnalyzer.Dfir.Language.CaseClock.Span(T(items[0]), T(items[^1]))} pe " +
                       (c.Standalone ? "o stație izolată (autonomă)" : "un sistem izolat de rețea") + "." +
                       (c.Standalone ? StandaloneVerdict(c) : auth == AirGapAuthorization.Authorized ? $" Autorizat: {basis}." : $" Conectivitate observată, necesită explicație: {basis}.") + " Evenimentul arată asocierea la rețeaua radio, nu traficul.";
            o.Add(Net(c, "AIRGAP-WIFI-ASSOCIATED", c.Standalone ? $"NECONFORM: asociere Wi-Fi pe o stație izolată: {g.Key}" : $"Asociere Wi-Fi pe un sistem izolat: {g.Key}", NetSeverity(c, auth, Severity.High), "WIRELESS", "WLAN-AutoConfig/Operational " + string.Join("/", items.Select(e => e.EventId).Distinct()), auth, basis,
                $"asociere la SSID „{g.Key}” ({items.Count}×)", items, $"SSID „{g.Key}”", g.Key, desc,
                "Evenimente WLAN-AutoConfig 8001 (conectat) sau 11001/11005 (asociere / securitate reușite) pe un sistem izolat de rețea sau autonom. Încercările eșuate singure nu sunt raportate ca asociere.",
                // Both alternatives assume an approved or harmless network; on a Standalone station no wireless link is allowed at all.
                c.Standalone ? [] : ["Adaptorul Wi-Fi poate fi folosit legitim într-o procedură aprobată (de exemplu rețea dedicată).", "SSID-ul poate aparține unei rețele locale fără ieșire în afară."]));
        }
    }

    // ---- Bluetooth: device nodes BTHENUM / BTHLE and Bluetooth pairing providers; the radio itself is a NIC-ADDED ----

    private static bool IsBluetoothRadio(Ctx c, TimelineEvent e)
    {
        var guid = F(e, "ClassGuid");
        return c.Data.Network.BluetoothClassGuids.Any(g => g.Equals(guid, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsBluetoothDeviceNode(string inst) => inst.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) || inst.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase) || inst.StartsWith("BTH\\", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex MacRx = new(@"DEV_(?<m>[0-9A-Fa-f]{12})", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static void Bluetooth(Ctx c, List<Finding> o)
    {
        var hits = new List<(TimelineEvent E, string Key, string Name)>();
        foreach (var e in c.Events)
        {
            if (InChannel(e, "Kernel-PnP", 400))
            {
                var inst = Instance(e);
                if (IsBluetoothDeviceNode(inst) && !IsBluetoothRadio(c, e))
                    hits.Add((e, MacRx.Match(inst) is { Success: true } m ? m.Groups["m"].Value.ToUpperInvariant() : inst, F(e, "DriverDescription", "DeviceDescription")));
            }
            else if (e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) && e.Source.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) &&
                     !e.Source.Contains("Kernel-PnP", StringComparison.OrdinalIgnoreCase))
                hits.Add((e, F(e, "DeviceAddress", "Address", "DeviceName", "Name") is { Length: > 0 } k ? k : "(dispozitiv nespecificat)", F(e, "DeviceName", "Name")));
        }
        foreach (var g in hits.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            var items = g.OrderBy(h => T(h.E)).ToList();
            var evs = items.Select(h => h.E).ToList();
            var (auth, basis) = Authorize(c, [g.Key, .. items.Select(h => h.Name).Where(n => n.Length > 0).Distinct()], c.Data.Network.BluetoothKeywords);
            var desc = $"Dispozitiv Bluetooth {g.Key}{(items[0].Name.Length > 0 ? " (" + items[0].Name + ")" : "")}: {LogAnalyzer.Dfir.Language.RoText.Count(evs.Count, "eveniment", "evenimente")} ({string.Join(", ", evs.Select(e => e.Source.StartsWith("EventLog:") ? e.Source[9..] + " " + e.EventId : e.Source).Distinct())}), {LogAnalyzer.Dfir.Language.CaseClock.Span(T(evs[0]), T(evs[^1]))} " +
                       "pe un sistem " + (c.Scope.Network == NetworkCategory.StandalonePc ? "autonom" : "izolat de rețea") + ". Nodul de dispozitiv Bluetooth sau evenimentul de asociere arată că dispozitivul a fost asociat sau descoperit; nu arată ce s-a transmis." +
                       (auth == AirGapAuthorization.Authorized ? $" Autorizat: {basis}." : $" Conectivitate observată, necesită explicație: {basis}.");
            o.Add(Net(c, "AIRGAP-BLUETOOTH-PAIRED", $"Dispozitiv Bluetooth asociat pe un sistem izolat: {g.Key}", NetSeverity(c, auth, Severity.Medium), "BLUETOOTH", "Kernel-PnP/Configuration 400 / Bluetooth", auth, basis,
                $"dispozitiv Bluetooth {g.Key} asociat/descoperit ({LogAnalyzer.Dfir.Language.RoText.Count(evs.Count, "eveniment", "evenimente")})", evs, $"dispozitiv Bluetooth {g.Key}", g.Key, desc,
                "Nod de dispozitiv Bluetooth (BTHENUM / BTHLE) creat de Kernel-PnP sau eveniment al furnizorilor Bluetooth, pe un sistem izolat de rețea sau autonom.",
                ["Dispozitive de intrare (tastatură, mouse) asociate legitim produc același nod.", "Nodul poate rămâne în urma unei descoperiri fără asociere finalizată."]));
        }
    }

    // ---- Phones, cameras and players over MTP / PTP (research 2026-11-07, plan P2.1): no drive letter, so no Removable Storage audit and no USBSTOR ----

    /// <summary>The Windows Portable Devices setup class.</summary>
    internal const string WpdClassGuid = "{eec5ad98-8080-425f-922a-dabf3de3f69a}";

    private static readonly Regex VidPidRx = new(@"VID_(?<v>[0-9A-Fa-f]{4})&PID_(?<p>[0-9A-Fa-f]{4})(?:[^\\]*)\\(?<s>[^\\\s""]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>A portable device node: WPD class, and not the SWD\WPDBUSENUM view of a disk or volume (a stick also appears there, already told by MEDIA-*).</summary>
    internal static bool IsPortableDeviceNode(string instance, string classGuid) =>
        classGuid.Equals(WpdClassGuid, StringComparison.OrdinalIgnoreCase) && !instance.StartsWith(@"SWD\WPDBUSENUM\", StringComparison.OrdinalIgnoreCase);

    private static void PortableDevices(Ctx c, List<Finding> o)
    {
        var hits = new List<(TimelineEvent E, string Key, string Name)>();
        foreach (var e in c.Events)
        {
            if (InChannel(e, "Kernel-PnP", 400))
            {
                var inst = Instance(e);
                if (IsPortableDeviceNode(inst, F(e, "ClassGuid")))
                    hits.Add((e, VidPidRx.Match(inst) is { Success: true } m ? $"VID_{m.Groups["v"].Value.ToUpperInvariant()}&PID_{m.Groups["p"].Value.ToUpperInvariant()} {m.Groups["s"].Value}" : inst,
                              F(e, "DriverDescription", "DeviceDescription")));
            }
            // review 2026-11-08: a WPD channel event counts only when it names a device that is not a stick's WPD view; events without a device id are not
            // merged into one invented "phone"
            else if ((InChannel(e, "WPD-MTPClassDriver") || InChannel(e, "WPD-ClassInstaller")) &&
                     F(e, "DeviceId", "DeviceInstanceId", "InstanceId") is { Length: > 0 } k && !k.StartsWith(@"SWD\WPDBUSENUM\", StringComparison.OrdinalIgnoreCase) &&
                     !k.Contains("USBSTOR", StringComparison.OrdinalIgnoreCase))
                hits.Add((e, k, F(e, "FriendlyName", "DeviceName")));
        }
        foreach (var g in hits.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            var items = g.OrderBy(h => T(h.E)).ToList();
            var evs = items.Select(h => h.E).ToList();
            var name = items.Select(h => h.Name).FirstOrDefault(n => n.Length > 0) ?? "";
            var (auth, basis) = Authorize(c, [g.Key, name], PortableKeywords);
            var shown = name.Length > 0 ? $"„{name}”" : g.Key;
            var desc = $"Dispozitiv portabil (telefon, cameră sau player, prin MTP/PTP) {shown}: {LogAnalyzer.Dfir.Language.RoText.Count(evs.Count, "eveniment", "evenimente")} " +
                       $"({string.Join(", ", evs.Select(e => e.Source.StartsWith("EventLog:") ? e.Source[9..] + " " + e.EventId : e.Source).Distinct())}), {LogAnalyzer.Dfir.Language.CaseClock.Span(T(evs[0]), T(evs[^1]))} pe un sistem " +
                       (c.Scope.Network == NetworkCategory.StandalonePc ? "autonom" : "izolat de rețea") + ". Un astfel de dispozitiv nu primește literă de disc: Windows nu ține evidența fișierelor copiate pe el, " +
                       "iar auditul „Removable Storage” nu îl acoperă. Constatarea arată că dispozitivul a fost conectat, nu ce s-a copiat." +
                       (auth == AirGapAuthorization.Authorized ? $" Autorizat: {basis}." : $" Necesită explicație: {basis}.");
            o.Add(Net(c, "AIRGAP-PORTABLE-DEVICE", $"Telefon sau cameră conectat(ă) pe un sistem izolat: {(name.Length > 0 ? name : g.Key)}", NetSeverity(c, auth, Severity.Medium), "PORTABLE DEVICE",
                "Kernel-PnP/Configuration 400 / WPD", auth, basis, $"dispozitiv portabil {shown} conectat ({LogAnalyzer.Dfir.Language.RoText.Count(evs.Count, "eveniment", "evenimente")})", evs,
                $"dispozitiv portabil {shown}", g.Key, desc,
                "Nod de dispozitiv din clasa Windows Portable Devices (WPD) creat de Kernel-PnP, sau eveniment al driverului MTP, pe un sistem izolat de rețea sau autonom.",
                ["Un telefon conectat doar la încărcat poate crea același nod dacă a fost deblocat în modul de transfer.", "Un aparat foto sau un cititor aprobat poate fi un mijloc de lucru legitim al stației."],
                plain: $"A fost conectat un telefon, o cameră sau un player ({shown}); Windows nu ține evidența fișierelor copiate pe un astfel de dispozitiv, deci nu se poate spune din jurnale ce s-a copiat",
                mitre: "T1052.001"));
        }
    }

    private static readonly IReadOnlyList<string> PortableKeywords = ["telefon", "phone", "MTP", "PTP", "camer", "cameră"];

    // ---- DHCP-Client: 50036 / 50037 / 50065 / 1103 ----

    private static readonly int[] DhcpIds = [50036, 50037, 50065, 1103];

    private static void Dhcp(Ctx c, List<Finding> o)
    {
        var evs = c.Events.Where(e => InChannel(e, "Dhcp-Client", DhcpIds)).OrderBy(e => T(e)).ToList();
        foreach (var g in evs.GroupBy(e => F(e, "InterfaceGuid", "InterfaceName", "Interface"), StringComparer.OrdinalIgnoreCase))
        {
            var (before, items) = SplitAtInstall(c, g.ToList());
            if (before.Count > 0) o.Add(NetworkHistory(c, "activitatea DHCP pe interfața", g.Key.Length > 0 ? g.Key : "nespecificată", before, "NETWORK INTERFACE", "Dhcp-Client/Operational " + string.Join("/", before.Select(e => e.EventId).Distinct())));
            if (items.Count == 0) continue;
            var ips = items.Select(e => F(e, "IPAddress", "IpAddress", "Address", "LeasedAddress")).Where(x => x.Length > 0).Distinct().ToList();
            var servers = items.Select(e => F(e, "DhcpServer", "ServerAddress", "DhcpServerAddress", "Server")).Where(x => x.Length > 0).Distinct().ToList();
            var gws = items.Select(e => F(e, "Gateway", "DefaultGateway", "Router")).Where(x => x.Length > 0).Distinct().ToList();
            var (auth, basis) = Authorize(c, [.. ips, .. servers, .. gws], c.Data.Network.NetworkKeywords.Where(_ => false).ToList());
            var desc = $"Clientul DHCP a înregistrat {LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "eveniment", "evenimente")} ({string.Join(", ", items.Select(e => e.EventId).Distinct())}) {LogAnalyzer.Dfir.Language.CaseClock.Span(T(items[0]), T(items[^1]))} pe " +
                       (c.Standalone ? "o stație izolată (autonomă)" : "un sistem izolat de rețea") + ". " +
                       (ips.Count > 0 ? $"Adresă: {string.Join(", ", ips)}" : "câmpul adresei IP lipsește din eveniment (șabloanele DHCP-Client 50036/50037/50065 nu îl conțin)") + (servers.Count > 0 ? $"; server DHCP: {string.Join(", ", servers)}" : "") + (gws.Count > 0 ? $"; gateway: {string.Join(", ", gws)}" : "") +
                       ". Semnificația exactă a ID-ului depinde de versiunea Windows; evenimentul arată activitatea clientului DHCP, nu un transfer de date." +
                       (c.Standalone ? StandaloneVerdict(c) : auth == AirGapAuthorization.Authorized ? $" Autorizat: {basis}." : $" Conectivitate observată, necesită explicație: {basis}.");
            o.Add(Net(c, "AIRGAP-DHCP-LEASE", (c.Standalone ? "NECONFORM: activitate DHCP pe o stație izolată" : "Activitate DHCP pe un sistem izolat") + (ips.Count > 0 ? ": " + string.Join(", ", ips) : ""), NetSeverity(c, auth, Severity.Medium), "NETWORK INTERFACE", "Dhcp-Client/Operational " + string.Join("/", items.Select(e => e.EventId).Distinct()),
                auth, basis, $"{LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "eveniment", "evenimente")} DHCP-Client{(ips.Count > 0 ? ", adresă " + string.Join(", ", ips) : "")}", items,
                ips.Count > 0 ? $"adresă {string.Join(", ", ips)}" : "adresă nespecificată în eveniment", servers.Count > 0 ? string.Join(", ", servers) : "necunoscută: serverul DHCP nu este în eveniment", desc,
                "Evenimente DHCP-Client (50036, 50037, 50065, 1103) pe un sistem izolat de rețea sau autonom: clientul DHCP a fost activ pe o interfață.",
                // The first alternative assumes an approved zone network; on a Standalone station there is none. The second is about the event itself and stays.
                c.Standalone ? ["Unele ID-uri DHCP-Client raportează eșecuri sau reînnoiri, nu un lease obținut."]
                             : ["Un server DHCP local al zonei poate atribui legitim adrese și într-un segment izolat.", "Unele ID-uri DHCP-Client raportează eșecuri sau reînnoiri, nu un lease obținut."]));
        }
    }

    // ---- NIC added: Kernel-PnP 400 with the Net class (or a Bluetooth radio) ----

    private static string[] SplitIds(string ids) => ids.Split([';', '|', ',', (char)10, (char)13], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void NicAdded(Ctx c, List<Finding> o)
    {
        var netGuid = c.Data.Network.NetClassGuid;
        // One adapter, one finding. A software or virtual bus (VMBus, ROOT, SWD) creates a new instance id for the same adapter again and again (customer run
        // 2026-12-22: wnetvsc.inf five times), so there the driver name is the adapter; on USB and PCI every instance is a device of its own.
        static string AdapterOf(TimelineEvent e)
        {
            var id = Instance(e);
            var name = F(e, "DriverDescription", "DeviceDescription", "DriverName");
            var bus = id.Split('\\')[0].ToUpperInvariant();
            return id.Length > 0 && name.Length > 0 && bus is "VMBUS" or "ROOT" or "SWD" ? bus + "|" + name.ToUpperInvariant() : id;
        }
        foreach (var g in c.Events.Where(e => InChannel(e, "Kernel-PnP", 400) && (F(e, "ClassGuid").Equals(netGuid, StringComparison.OrdinalIgnoreCase) || IsBluetoothRadio(c, e)))
                                   .Where(e => Instance(e).Length > 0).GroupBy(AdapterOf, StringComparer.OrdinalIgnoreCase))
        {
            var items = g.OrderBy(e => T(e)).ToList();
            bool radio = IsBluetoothRadio(c, items[0]);
            var instance = Instance(items[0]);
            var instances = items.Select(e => Instance(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool kernelDebug = AdapterKinds.IsKernelDebug(instance);
            var name = F(items[0], "DriverDescription", "DeviceDescription", "DriverName");
            var (kindOf, kindWhy) = AdapterKinds.Classify(name, instance, SplitIds(F(items[0], "CompatibleIds", "HardwareIds")), F(items[0], "Service", "DriverName"), "Net", c.Data.Network.VirtualAdapterWords);
            bool virt = !radio && kindOf == AdapterKind.Virtual;
            bool outbound = !radio && kindOf is AdapterKind.PhoneTethering or AdapterKind.Cellular;
            var sev = kernelDebug ? Severity.Info : virt ? Sev(c, Severity.Low) : outbound ? Sev(c, Severity.High) : Sev(c, Severity.Medium);
            var kind = radio ? "adaptor Bluetooth" : virt ? "adaptor de rețea virtual" : outbound || kindOf == AdapterKind.UsbEthernet ? "adaptor de rețea: " + AdapterKinds.Describe(kindOf) : "adaptor de rețea fizic";
            var desc = $"Kernel-PnP a configurat {kind} {(name.Length > 0 ? "„" + name + "” " : "")}({string.Join(", ", instances.Take(10))}{(instances.Count > 10 ? $" și încă {instances.Count - 10}" : "")}) {LogAnalyzer.Dfir.Language.CaseClock.Span(T(items[0]), T(items[^1]))}{(items.Count > 1 ? $" ({PlainPhrases.Times(items.Count)})" : "")} pe un sistem " +
                       (c.Scope.Network == NetworkCategory.StandalonePc ? "autonom" : "izolat de rețea") + ". Evenimentul 400 apare la prima instalare și la schimbări de driver: nu dovedește un adaptor nou fizic și nu arată dacă a fost activat sau folosit. " +
                       (kernelDebug ? "Este adaptorul de depanare a nucleului pe care Windows îl instalează pe orice calculator, nu o placă de rețea adăugată de cineva. " : "") +
                       (virt ? "Adaptorul pare virtual (listă de date), deci nu este neapărat o ieșire din sistem. " : "") +
                       (outbound ? $"Tip stabilit: {kindWhy}; un astfel de adaptor poate da stației acces la internet independent de rețeaua stației. " : kindOf == AdapterKind.UsbEthernet && !radio ? $"Tip stabilit: {kindWhy}; un cablu de rețea poate fi legat fără a trece prin placa integrată. " : "") +
                       "Activarea/dezactivarea adaptorului nu este înregistrată separat în sursele colectate.";
            o.Add(Net(c, "AIRGAP-NIC-ADDED", $"{(kernelDebug ? "Adaptorul de depanare Windows" : radio ? "Adaptor Bluetooth" : "Adaptor de rețea")} configurat pe un sistem izolat: {(name.Length > 0 ? name : instance)}{(outbound || kindOf == AdapterKind.UsbEthernet && !radio ? " (" + AdapterKinds.Describe(kindOf) + ")" : "")}", sev, radio ? "BLUETOOTH" : kindOf == AdapterKind.PhoneTethering && !radio ? "PHONE" : "NETWORK INTERFACE", "Kernel-PnP/Configuration 400", AirGapAuthorization.Undefined,
                "profilul de proceduri nu conține o listă de adaptoare autorizate", $"{kind} configurat ({items.Count}×)", items, instance, "necunoscută: adaptorul nu indică o destinație", desc,
                "Eveniment Kernel-PnP 400 pentru un dispozitiv din clasa Net (sau radio Bluetooth) pe un sistem izolat de rețea sau autonom.",
                ["Reinstalarea driverului, o actualizare Windows sau prima pornire a unui adaptor integrat produc același eveniment.", "Adaptorul poate fi dezactivat în BIOS sau în Windows fără a lăsa alte urme în aceste surse."],
                // the name first, then what kind of card it is (lab WS02: „…care nu iese neapărat din calculator „kdnic.inf” pe calculatorul izolat”)
                plain: "Windows a configurat pe calculatorul izolat " + (name.Length > 0 ? $"placa {PlainPhrases.Q(name)}: " : "") + (kernelDebug ? "adaptorul de depanare pe care îl are orice Windows, nu o placă de rețea adăugată" : radio ? "un adaptor Bluetooth (radio fără fir)" : virt ? "o placă de rețea virtuală, care nu iese neapărat din calculator"
                        : outbound ? "o placă de rețea de tip telefon sau modem celular, care poate da calculatorului acces la Internet pe lângă rețeaua lui"
                        : kindOf == AdapterKind.UsbEthernet ? "o placă de rețea pe USB, care poate lega un cablu de rețea fără să treacă prin placa obișnuită" : "o placă de rețea nouă sau reinstalată") +
                       (items.Count > 1 ? $" ({PlainPhrases.Times(items.Count)})" : "")));
        }
    }
}
