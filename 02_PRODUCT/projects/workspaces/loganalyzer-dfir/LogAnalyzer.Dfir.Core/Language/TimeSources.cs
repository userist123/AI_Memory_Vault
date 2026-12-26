using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Devices;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// What the time of a row means, in Romanian. The parsers write <c>TimeSemantics</c> in English or Romanian; rules compare those texts and old cases
/// store them, so they are not translated at the source: every place that SHOWS one to the reader goes through <see cref="Ro"/>.
/// </summary>
public static class TimeSources
{
    private static readonly Dictionary<string, string> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["recorded"] = "ora înregistrată de sursă",
        ["Registry LastWrite (cheie)"] = "ultima scriere a cheii de registru",
        ["Linie de jurnal text"] = "ora scrisă în linia jurnalului",
        ["event recorded"] = "ora la care a fost înregistrat evenimentul",
        ["collection time (snapshot)"] = "ora colectării (instantaneu)",
        ["page visit (visits.visit_time)"] = "vizitarea paginii (visits.visit_time)",
        ["page visit (moz_historyvisits.visit_date)"] = "vizitarea paginii (moz_historyvisits.visit_date)",
        ["download started (downloads.start_time)"] = "începutul descărcării (downloads.start_time)",
        ["download recorded (moz_annos.dateAdded)"] = "înregistrarea descărcării (moz_annos.dateAdded)",
        ["target file last modified, as recorded in the link header"] = "ultima modificare a fișierului țintă, cum o reține scurtătura (nu ora deschiderii)",
        ["item last used through this application (Jump List DestList)"] = "ultima folosire a elementului prin această aplicație (Jump List)",
        ["task registration date (RegistrationInfo/Date, author-supplied)"] = "data înregistrării activității, scrisă de autorul ei",
        ["Defender detection time (not in the file)"] = "ora detecției Defender (nu este în fișier)",
        ["deletion time written when the item was sent to the Recycle Bin ($I FILETIME, UTC)"] = "ora ștergerii, scrisă la trimiterea în Coșul de reciclare",
        ["change journal record (operation closed)"] = "înregistrare din jurnalul de modificări al discului (operație încheiată)",
        ["device first installed (section start)"] = "prima instalare a dispozitivului (începutul secțiunii din jurnalul de instalare)",
        ["flow first seen"] = "prima apariție a fluxului de rețea",
        ["packet captured"] = "ora capturării pachetului",
        ["last execution (BAM)"] = "ultima rulare (BAM)",
        ["last run (prefetch)"] = "ultima rulare (Prefetch)",
        ["previous run (prefetch)"] = "o rulare anterioară (Prefetch)",
        ["file last modified (ShimCache) — not execution"] = "ultima modificare a fișierului (ShimCache), nu ora rulării",
        ["Amcache entry last written (≈ first seen / install)"] = "ultima scriere a intrării Amcache (aproximativ prima apariție sau instalarea)",
        ["last write of the key before it was deleted (not the time of deletion, which the hive does not keep)"] = "ultima scriere a cheii înainte de ștergere (nu ora ștergerii, pe care registrul nu o păstrează)",
        ["key last written"] = "ultima scriere a cheii de registru",
        ["service key last written (any change to the key)"] = "ultima scriere a cheii serviciului (orice schimbare a cheii)",
        ["Run key last written (not this value's creation)"] = "ultima scriere a cheii Run (nu momentul adăugării acestei valori)",
        ["last run from Explorer / Start menu (GUI, UserAssist)"] = "ultima pornire din Explorer sau din meniul Start (UserAssist)",
        ["MountPoints2 key last written (the profile's last use of this volume)"] = "ultima scriere a cheii MountPoints2 (ultima folosire a volumului în acel profil)",
        ["Winlogon key last written"] = "ultima scriere a cheii Winlogon",
        ["IFEO subkey last written"] = "ultima scriere a subcheii IFEO",
        ["SRUM interval end (~1h aggregate)"] = "sfârșitul intervalului SRUM (date adunate pe aproximativ o oră)",
        ["TaskCache key last written (no Tasks key for this entry)"] = "ultima scriere a cheii TaskCache (intrarea nu are cheie în Tasks)",
        ["Tasks subkey last written (DynamicInfo registration time unavailable)"] = "ultima scriere a subcheii Tasks (ora înregistrării nu este disponibilă)",
        ["no time recorded (MountedDevices keeps the identity, not when)"] = "fără oră (MountedDevices păstrează identitatea, nu momentul)",
        [UsbDeviceTimes.FirstInstall] = "prima instalare a dispozitivului USB",
        [UsbDeviceTimes.LastInstall] = "ultima instalare a dispozitivului USB (se schimbă la actualizarea driverului)",
        [UsbDeviceTimes.LastInstallBefore] = "ultima instalare a dispozitivului USB (se schimbă la actualizarea driverului)",
        ["USB device last arrival (DEVPKEY 0066)"] = "ultima conectare a dispozitivului USB",
        ["USB device last removal (DEVPKEY 0067)"] = "ultima scoatere a dispozitivului USB",
        [LogAnalyzer.Dfir.Devices.DeviceMigration.Meaning] = "ultima prezență a dispozitivului USB dinaintea actualizării Windows",
        ["device instance key last written"] = "ultima scriere a cheii dispozitivului",
        ["no time of its own (FeatureUsage keeps only a number)"] = "fără oră proprie (Windows ține numai de câte ori a fost folosit programul)",
        ["screen last arrival (DEVPKEY 0066)"] = "ultima conectare a ecranului",
        ["screen first install (DEVPKEY 0065)"] = "prima instalare a ecranului",
        ["screen last install (DEVPKEY 0064)"] = "ultima instalare a ecranului",
        ["ComDlg32 key last written: the moment of the most recent choice in this list (the value named first in MRUListEx)"] = "ultima scriere a cheii ComDlg32: momentul celei mai recente alegeri din această listă",
        ["no time of its own (only the newest entry of the key, the one named first in MRUListEx, has the key's time)"] = "fără oră proprie (numai cea mai nouă intrare a cheii are ora cheii)",
        ["BagMRU key last written: the last time Explorer updated this folder's entry (not the first time it was opened, and not proof that a file was read)"] = "ultima actualizare a folderului de către Explorer (nu prima deschidere și nu dovada citirii unui fișier)",
        ["parent BagMRU key last written: the newest entry of that key (only the first entry of MRUListEx carries it); not the first time it was opened, and not proof that a file was read"] = "ultima scriere a cheii părinte BagMRU, valabilă pentru cea mai nouă intrare (nu prima deschidere și nu dovada citirii unui fișier)",
        ["no time of its own: only the newest entry of the parent BagMRU key has the key's time"] = "fără oră proprie (numai cea mai nouă intrare a cheii părinte are ora ei)",
        ["RecentDocs key last written (time of the newest entry only)"] = "ultima scriere a cheii RecentDocs (ora doar a celei mai noi intrări)",
        ["no time of its own (only the newest entry of the key has the key's time)"] = "fără oră proprie (numai cea mai nouă intrare a cheii are ora cheii)",
        ["no time of its own (the key does not say which entry is the newest)"] = "fără oră proprie (cheia nu spune care intrare este cea mai nouă)",
        ["MUICache values carry no time per program (the key's last write time is the last change of the whole list, shown only as ListLastModified)"] = "MUICache nu păstrează o oră pentru fiecare program (cheia are doar ora ultimei schimbări a listei)",
        ["last open by that Office application ([T] FILETIME, UTC)"] = "ultima deschidere în aplicația Office respectivă",
        ["file last-modified time recorded by the indexer's gatherer (SystemIndex_Gthr.LastModified)"] = "ora ultimei modificări a fișierului, reținută de indexatorul Windows Search",
        ["the gatherer row has no valid LastModified (SystemIndex_Gthr.LastModified)"] = "fără oră valabilă în rândul indexatorului",
        ["file modified time held by the index (System.DateModified)"] = "ora modificării fișierului, din index (System.DateModified)",
        ["index gather time (System.Search.GatherTime); no valid DateModified"] = "ora indexării (nu există o oră de modificare valabilă)",
        ["the index entry has no valid time (System.DateModified, System.Search.GatherTime)"] = "intrarea din index nu are o oră valabilă",
        ["Last write time of the saved file as recorded in the tab (not the time of typing)"] = "ultima scriere a fișierului salvat, reținută în fila Notepad (nu ora tastării)",
        ["Notepad tab state has no time (unsaved tab or no valid time in the file)"] = "fila Notepad nu are o oră (nesalvată sau fără oră valabilă)",
        ["Command start time din transcrierea PowerShell: ora locală a stației, fără fus orar în fișier"] = "ora pornirii comenzii din transcrierea PowerShell: ora locală a stației, fără fus orar în fișier",
        ["connection start (Zeek)"] = "începutul conexiunii (Zeek)",
        ["DNS query seen (Zeek)"] = "interogare DNS observată (Zeek)",
        ["HTTP request seen (Zeek)"] = "cerere HTTP observată (Zeek)",
        ["TLS handshake seen (Zeek)"] = "negociere TLS observată (Zeek)",
        ["notice raised (Zeek)"] = "notificare emisă (Zeek)",
    };

    // the texts a parser builds around a value it read
    private static readonly (Regex Shape, string Romanian)[] Shapes =
    [
        (new(@"^Defender detection time \((?<x>.+)\)$"), "ora detecției Defender (${x})"),
        (new(@"^(?<x>.+): key last written \(time of the newest entry\)$"), "${x}: ultima scriere a cheii (ora celei mai noi intrări)"),
        (new(@"^(?<x>.+): no time of its own \(only the newest entry has the key time\)$"), "${x}: fără oră proprie (numai cea mai nouă intrare are ora cheii)"),
    ];

    /// <summary>The Romanian form; a text that is not in the table (already Romanian, or from a newer parser) is returned as it is.</summary>
    public static string Ro(string semantics)
    {
        var s = (semantics ?? "").Trim();
        if (Table.TryGetValue(s, out var t)) return t;
        foreach (var (shape, romanian) in Shapes)
            if (shape.Match(s) is { Success: true } m) return m.Result(romanian);
        return s;
    }
}
