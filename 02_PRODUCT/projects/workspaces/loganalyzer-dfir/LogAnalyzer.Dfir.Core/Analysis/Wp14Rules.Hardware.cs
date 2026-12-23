using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

public static partial class Wp14Rules
{
    // ---- D4: the kind of every adapter on the station, from the facts collector (the event-log side is AIRGAP-NIC-ADDED) ----

    /// <summary>
    /// AIRGAP-ADAPTER-KIND: an adapter that can reach a network outside the station without the station's own cable (a phone used as a modem, a cellular modem, a USB
    /// Ethernet card) and that was installed in the case period (or whose install time is unknown). Virtual adapters are excluded. An adapter whose
    /// Kernel-PnP 400 event is in the timeline is already reported by AIRGAP-NIC-ADDED, with the same kind named.
    /// </summary>
    private static void AdapterKindsFromFacts(Ctx c, List<Finding> o)
    {
        var f = c.Facts;
        if (f is null) return;
        var seen = c.Events.Where(e => InChannel(e, "Kernel-PnP", 400)).Select(Instance).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var a in f.Adapters.OrderBy(x => x.FirstInstallUtc))
        {
            var (kind, why) = AdapterKinds.Classify(a.Name, a.InstanceId, a.CompatibleIds, a.Service, a.PnpClass, c.Data.Network.VirtualAdapterWords);
            if (kind is not (AdapterKind.PhoneTethering or AdapterKind.Cellular or AdapterKind.UsbEthernet)) continue;
            if (seen.Contains(a.InstanceId)) continue;
            bool periodSet = c.Scope.PeriodFromUtc is not null || c.Scope.PeriodToUtc is not null;
            if (periodSet && a.FirstInstallUtc is not null && !c.InPeriod(a.FirstInstallUtc)) continue;
            var timeNote = a.FirstInstallUtc is { } t ? $"primul instalat: {Time(t)}" : "momentul instalării nu este înregistrat de Windows, deci nu se poate spune dacă adaptorul este nou";
            var sev = kind == AdapterKind.UsbEthernet ? Sev(c, Severity.Medium) : Sev(c, Severity.High);
            var desc = $"Pe sistemul {ScopeWord(c)} este listat adaptorul „{a.Name}” ({a.InstanceId}): {why}; {timeNote}; stare: {(a.Enabled ? "activat" : "dezactivat")}. " +
                       (kind == AdapterKind.UsbEthernet ? "Un adaptor Ethernet pe USB poate lega stația la o altă rețea fără a atinge placa de rețea integrată. " : "Un telefon sau un modem celular dă stației acces direct la internet, independent de rețeaua stației. ") +
                       "Lista arată că adaptorul există, nu că a fost folosit: pentru folosire se citesc NetworkProfile, DHCP-Client și SRUM.";
            o.Add(Chan(c, "AIRGAP-ADAPTER-KIND", $"{AdapterKinds.Describe(kind)}: {a.Name}", sev, kind == AdapterKind.PhoneTethering ? "PHONE" : "NETWORK INTERFACE", "Inventar adaptoare (Win32_NetworkAdapter / PnP)",
                $"{AdapterKinds.Describe(kind)} „{a.Name}” ({(a.Enabled ? "activat" : "dezactivat")})", a.FirstInstallUtc ?? f.CollectedUtc, null, "necunoscut: inventarul nu conține contul", a.InstanceId, "necunoscută: adaptorul nu indică o destinație", "rețea externă posibilă", desc,
                $"Adaptor din clasa Net clasificat ca {AdapterKinds.Describe(kind)} după clasa PnP, identificatorii compatibili, serviciul și descrierea, instalat în perioada cazului sau cu moment necunoscut.",
                ["Un telefon conectat doar pentru încărcare poate lăsa un adaptor RNDIS în lista de dispozitive, fără să fi fost folosit ca modem.", "Un adaptor USB Ethernet poate fi cel aprobat pentru mentenanța unei stații fără placă integrată.", "Un adaptor rămas din configurarea inițială nu mai este conectat."],
                [FactRef(c, $"adapters/{a.InstanceId}", $"{a.Name}: {AdapterKinds.Describe(kind)}")], [$"airgap_facts adapters/{a.InstanceId}"], "T1599", SemanticType.Presence));
        }
    }

    // ---- D11: BadUSB ----

    /// <summary>
    /// AIRGAP-BADUSB-PATTERN: a new external keyboard (HID keyboard class, not PS/2 or built in) connected and a shell started within the window (30 s by default).
    /// A device that acts as a keyboard and types a command is the way a programmable USB stick works; a person who plugs a keyboard in and opens a console
    /// produces the same pair, so the finding states the order in time and nothing more.
    /// </summary>
    private static void BadUsb(Ctx c, List<Finding> o)
    {
        var l = c.Data.Channels;
        bool IsExternal(string inst, TimelineEvent e)
        {
            // Internal keyboards are recognised by the enumerator prefix only (ACPI\ device, or a HID child whose parent is an ACPI\ / PCI\ controller, as an I2C-HID keyboard is).
            // Never by a substring such as "I2C" in the instance id or the parent: a USB serial number is chosen by whoever builds the device.
            if (inst.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase)) return false;
            var parent = F(e, "ParentDeviceInstanceId", "ParentId", "ParentInstanceId", "Parent");
            if (parent.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase) || parent.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) return false;
            return inst.StartsWith("HID\\VID_", StringComparison.OrdinalIgnoreCase) || inst.StartsWith("USB\\VID_", StringComparison.OrdinalIgnoreCase) || inst.StartsWith("HID\\{",StringComparison.OrdinalIgnoreCase) || inst.StartsWith("BTHLE", StringComparison.OrdinalIgnoreCase);
        }
        var arrivals = new List<(TimelineEvent E, string Inst, string Name)>();
        foreach (var e in c.Events)
        {
            bool pnp = InChannel(e, "Kernel-PnP", 400) || InChannel(e, "DriverFrameworks-UserMode", 2003, 2100) || Ev(e, "Security", 6416);
            if (!pnp) continue;
            var inst = Instance(e);
            var cls = F(e, "ClassGuid", "ClassId");
            var name = F(e, "DriverDescription", "DeviceDescription");
            if (!IsExternal(inst, e)) continue;
            bool kb = l.KeyboardClassGuids.Any(g => g.Equals(cls, StringComparison.OrdinalIgnoreCase)) || l.KeyboardWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (kb && T(e) is not null) arrivals.Add((e, inst, name));
        }
        if (arrivals.Count == 0) return;
        // A device that appeared earlier was present before: only the first arrival of an instance is "new". Exceptions: an instance with a Windows-generated id (no real serial: the last
        // segment contains '&') is just a port, and a different device can sit in it, so it is new again after a gap of more than 24 hours. A known VID/PID on a different port has a
        // different instance id and is therefore its own first arrival.
        static bool SerialLess(string inst) => inst[(inst.LastIndexOf('\\') + 1)..].Contains('&');
        var fresh = new List<(TimelineEvent E, string Inst, string Name)>();
        foreach (var g in arrivals.GroupBy(a => a.Inst, StringComparer.OrdinalIgnoreCase))
        {
            var ord = g.OrderBy(x => T(x.E)).ToList();
            for (int i = 0; i < ord.Count; i++)
                if (i == 0 || SerialLess(g.Key) && (T(ord[i].E)!.Value - T(ord[i - 1].E)!.Value).TotalHours > 24) fresh.Add(ord[i]);
        }
        arrivals = fresh;
        var logonTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var le in c.Events.Where(x => Ev(x, "Security", 4624)))
            if (F(le, "TargetLogonId") is { Length: > 0 } lid) logonTypes[lid] = F(le, "LogonType").Trim();
        bool IsInteractiveUser(ProcStart p)
        {
            var u = p.User.Trim();
            var bare = u.Contains('\\') ? u[(u.LastIndexOf('\\') + 1)..] : u;
            if (bare.Length > 0 && (PiiMasker.IsBuiltIn(bare) || bare.EndsWith('$') || bare.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) || bare.Equals("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase) || bare.Equals("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase))) return false;
            if (u.StartsWith("S-1-5-18", StringComparison.Ordinal) || u.StartsWith("S-1-5-19", StringComparison.Ordinal) || u.StartsWith("S-1-5-20", StringComparison.Ordinal)) return false;
            var lid = p.LogonId.Trim();
            if (lid.Equals("0x3e7", StringComparison.OrdinalIgnoreCase) || lid.Equals("0x3e5", StringComparison.OrdinalIgnoreCase) || lid.Equals("0x3e4", StringComparison.OrdinalIgnoreCase)) return false;
            if (lid.Length > 0 && logonTypes.TryGetValue(lid, out var lt) && lt.Length > 0 && lt is not ("2" or "10" or "11")) return false;
            return true;
        }
        // Prefetch rows rarely name the user: take it from the row, else from a BAM row of the same program within a minute; unresolved means "de verificat", never High.
        var bam = c.Events.Where(x => x.Source == "BAM" && x.User.Length > 0 && T(x) is not null).ToList();
        string PrefetchUser(TimelineEvent pf)
        {
            if (pf.User.Length > 0) return pf.User;
            var exe = pf.Process;
            return bam.Where(b => (b.Process.Length > 0 ? b.Process : WinPath.GetFileName(b.Path)).Equals(exe, StringComparison.OrdinalIgnoreCase) && Math.Abs((T(b)!.Value - T(pf)!.Value).TotalSeconds) <= 60)
                      .Select(b => b.User).FirstOrDefault() ?? "";
        }
        bool IsShell(string image) => image.Length > 0 && l.ShellImages.Contains(WinPath.GetFileName(image.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
        var shells = ProcessStarts(c.Events).Where(p => IsShell(p.Image) && T(p.Event) is not null && IsInteractiveUser(p)).Select(p => (p.Event, Name: WinPath.GetFileName(p.Image), Kind: $"{p.Event.Source[9..]} {p.Event.EventId}", UserKnown: true))
            .Concat(c.Events.Where(e => e.Source == "Prefetch" && IsShell(e.Process) && T(e) is not null)
                .Select(e => (E: e, U: PrefetchUser(e))).Where(x => x.U.Length == 0 || IsInteractiveUser(new ProcStart(x.E, x.E.Process, "", null, "", x.U)))
                .Select(x => (x.E, x.E.Process, "Prefetch", x.U.Length > 0))).ToList();
        if (shells.Count == 0) return;
        foreach (var g in arrivals.GroupBy(a => a.Inst, StringComparer.OrdinalIgnoreCase))
        {
            (TimelineEvent Key, TimelineEvent Shell, string ShellName, string ShellKind, double Seconds, bool UserKnown)? best = null;
            foreach (var a in g.OrderBy(x => T(x.E)))
                foreach (var s in shells.OrderBy(x => x.Item4 ? 0 : 1).ThenBy(x => T(x.Item1)))
                {
                    var dt = (T(s.Item1)!.Value - T(a.E)!.Value).TotalSeconds;
                    if (dt < 0 || dt > l.BadUsbSeconds) continue;
                    best = (a.E, s.Item1, s.Item2, s.Item3, dt, s.Item4);
                    break;
                }
            if (best is not { } b) continue;
            var name = g.Select(x => x.Name).FirstOrDefault(n => n.Length > 0) ?? "tastatură";
            var desc = $"Tastatura „{name}” ({g.Key}) a fost configurată de Windows la {Time(T(b.Key))}, iar {b.ShellName} a pornit la {Time(T(b.Shell))}, la {b.Seconds:0} secunde după ({b.ShellKind}), într-un interval de cel mult {l.BadUsbSeconds} secunde, pe un sistem {ScopeWord(c)}. " +
                       (b.UserKnown ? "" : "Utilizatorul consolei este de verificat: Prefetch nu spune ce utilizator a pornit consola și nu există o urmă BAM a aceluiași program în același interval, deci nu se poate exclude un serviciu sau un cont de sistem. ") +
                       "Un dispozitiv USB programat să se prezinte drept tastatură poate scrie și porni o comandă fără intervenția utilizatorului în câteva secunde. Ordinea în timp nu dovedește că dispozitivul a tastat comanda: un utilizator care conectează o tastatură și deschide o consolă produce același șir de evenimente.";
            o.Add(Chan(c, "AIRGAP-BADUSB-PATTERN", $"Tastatură nouă urmată de o consolă în {b.Seconds:0} secunde: {name}", Sev(c, b.UserKnown ? Severity.High : Severity.Medium), "USB", "Kernel-PnP 400 / DriverFrameworks / 6416 și 4688 / Sysmon 1 / Prefetch",
                $"tastatură nouă, {b.ShellName} pornit după {b.Seconds:0} secunde", T(b.Key), T(b.Shell), UnknownWho, g.Key, "execuție de comenzi posibilă, comandă necunoscută", "necunoscută: evenimentul nu arată ce s-a tastat",
                desc, "Corelație în timp între conectarea unui dispozitiv din clasa tastatură (extern, HID / USB) și pornirea unui interpretor de comenzi în fereastra din fișierul de date.",
                ["Un utilizator conectează o tastatură externă și deschide o consolă, ca la o intervenție obișnuită.", "Un comutator KVM sau o stație de andocare reîntoarce tastatura și produce evenimentul de configurare fără un dispozitiv nou.", "Un administrator conectează o tastatură și rulează un script de mentenanță aprobat."],
                [Ref(b.Key, $"{b.Key.EventId} tastatură {g.Key}"), Ref(b.Shell, $"{b.ShellKind} {b.ShellName}")], [$"{b.Key.Source} {b.Key.EventId} {b.Key.Locator}".Trim(), $"{b.Shell.Source} {b.Shell.EventId} {b.Shell.Locator}".Trim()], "T1200", SemanticType.Correlation,
                Confidence.Medium, Classification.Correlated));
        }
    }

    // ---- D15: camera, microphone, speakers ----


    /// <summary>
    /// AIRGAP-COVERT-HARDWARE: cameras, microphones and sound devices that are present and enabled. Compared with the camera / microphone policy (control P19)
    /// and the manual check M09 (the camera is covered). A microphone and a speaker together are also an acoustic channel; a camera aimed at the screen is an optical one.
    /// </summary>
    private static void CovertHardware(Ctx c, List<Finding> o)
    {
        var f = c.Facts;
        if (f is null || f.Hardware.Count == 0) return;
        var enabled = f.Hardware.Where(h => h.Enabled).Select(h => (H: h, K: HardwareKinds.Of(h))).ToList();
        var cams = enabled.Where(x => x.K == HardwareKind.Camera).Select(x => x.H).ToList();
        var mics = enabled.Where(x => x.K == HardwareKind.Microphone).Select(x => x.H).ToList();
        var spk = enabled.Where(x => x.K == HardwareKind.Speaker).Select(x => x.H).ToList();
        if (cams.Count + mics.Count + spk.Count == 0) return;
        bool camBlocked = f.WebcamPolicy.Equals("Deny", StringComparison.OrdinalIgnoreCase), micBlocked = f.MicrophonePolicy.Equals("Deny", StringComparison.OrdinalIgnoreCase);
        bool exposed = cams.Count > 0 && !camBlocked || mics.Count > 0 && !micBlocked;
        string Pol(string v) => v.Length == 0 ? "nesetată" : v;
        var parts = new List<string>();
        if (cams.Count > 0) parts.Add($"{LogAnalyzer.Dfir.Language.RoText.Count(cams.Count, "cameră activă", "camere active")} ({string.Join(", ", cams.Take(3).Select(h => h.Name))}); politica de acces la cameră: {Pol(f.WebcamPolicy)}");
        if (mics.Count > 0) parts.Add($"{LogAnalyzer.Dfir.Language.RoText.Count(mics.Count, "microfon activ", "microfoane active")} ({string.Join(", ", mics.Take(3).Select(h => h.Name))}); politica de acces la microfon: {Pol(f.MicrophonePolicy)}");
        if (spk.Count > 0) parts.Add($"{LogAnalyzer.Dfir.Language.RoText.Count(spk.Count, "ieșire audio activă", "ieșiri audio active")} ({string.Join(", ", spk.Take(3).Select(h => h.Name))})");
        var desc = $"Pe sistemul {ScopeWord(c)}: {string.Join("; ", parts)}. " +
                   (exposed ? "Politica nu blochează accesul aplicațiilor la cel puțin unul dintre ele (control P19). " : "Politica P19 blochează accesul aplicațiilor, dar dispozitivele rămân prezente și pornite la nivel de driver. ") +
                   "O cameră poate fotografia ecranul, un microfon poate înregistra conversații din încăpere, iar difuzoarele pot transmite sunete în afara stației (canal acoustic). Lista arată ce echipament există, nu că a fost folosit; acoperirea fizică a camerei se verifică la control (verificarea manuală M09).";
        // one informational sentence, no weight: what Windows noted about the last use. Without such a row nothing is said, because the registry of an account may not be in the case.
        var usedRows = new List<TimelineEvent>();
        static bool FromHistory(TimelineEvent u) => u.Fields.ContainsKey(CapabilityUse.HistoryField);   // the database of Windows 11, not the registry
        string LastUse(string device, string said)
        {
            if (c.Events.Where(e => e.Source == CapabilityUse.EventSource && e.Time.IsKnown && e.Fields.TryGetValue(CapabilityUse.DeviceField, out var d) && d == device).MaxBy(e => e.Time.Utc) is not { } u) return "";
            usedRows.Add(u);
            // a case can hold the registry of several stations: whose row this is, and which evidence
            var unsure = u.Fields.GetValueOrDefault("AccessBlocked") != "?" ? "" : said.EndsWith('ă') ? " sau numai cerută" : " sau numai cerut";   // the row does not say whether Windows refused it
            return $"{said}{unsure} de {(u.Process.Length > 0 ? u.Process : "un program al cărui nume nu este în evidență")} ({LogAnalyzer.Dfir.Language.CaseClock.At(u.Time.Utc)}; {(u.Host.Length > 0 ? $"{(FromHistory(u) ? "istoricul" : "registrul")} stației {u.Host}, " : "")}proba {u.EvidenceId})";
        }
        var used = new[] { LastUse(CapabilityUse.Camera, "camera a fost folosită"), LastUse(CapabilityUse.Microphone, "microfonul a fost folosit") }.Where(x => x.Length > 0).ToList();
        if (used.Count > 0) desc += $" Separat, {(usedRows.Exists(FromHistory) ? "urmele copiate" : "registrul copiat")} în caz arată ultima folosire notată de Windows: {string.Join("; ", used)}. Aceasta arată programul, nu ce s-a filmat sau s-a înregistrat.";
        var evidence = enabled.Where(x => x.K != HardwareKind.Sound).Take(10).Select(x => FactRef(c, $"hardware/{x.H.InstanceId}", $"{x.H.Name} ({x.H.PnpClass}), {(x.H.Enabled ? "activat" : "dezactivat")}")).ToList();
        var usedRefs = usedRows.Select(u => Ref(u, $"Ultima folosire notată de Windows: {u.Process}")).ToList();
        o.Add(Chan(c, "AIRGAP-COVERT-HARDWARE", $"Cameră, microfon sau difuzoare active pe un sistem izolat: {cams.Count + mics.Count + spk.Count}", exposed ? Sev(c, Severity.Medium) : Sev(c, Severity.Low), "USB", "Inventar dispozitive (clase Camera, Image, MEDIA, AudioEndpoint)",
            string.Join("; ", parts), f.CollectedUtc, null, "necunoscut: inventarul nu conține contul", "camere, microfoane, difuzoare", "necunoscută: este echipament, nu un transfer", "mediul fizic din jurul stației",
            desc, "Dispozitive din clasele Camera, Image și AudioEndpoint (și din MEDIA, după nume) cu stare activată, comparate cu politica de acces la cameră și microfon.",
            ["Majoritatea laptopurilor și monitoarelor au cameră și microfon integrate; prezența lor este normală, iar acoperirea fizică și politica sunt măsurile.", "Difuzoarele sau căștile pot fi necesare pentru lucru (alarme, apeluri de serviciu).", "Un dispozitiv listat poate fi dezactivat în BIOS fără să dispară din listă."],
            [.. evidence.Count > 0 ? evidence : [FactRef(c, "hardware", "inventar echipamente")], .. usedRefs], enabled.Take(5).Select(x => $"airgap_facts hardware/{x.H.InstanceId}").ToList(), "", SemanticType.Configuration));
    }
}
