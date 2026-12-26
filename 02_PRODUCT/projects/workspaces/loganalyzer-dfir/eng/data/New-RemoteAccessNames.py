#!/usr/bin/env python3
"""Makes LogAnalyzer.Dfir.Core/Analysis/Data/remote_access_names.json from the folder yaml/ of https://github.com/magicsword-io/LOLRMM (Apache-2.0).

    python3 -I New-RemoteAccessNames.py <folder yaml> <commit> <commit date, yyyy-mm-dd> <output .json> <remote_access_tools.json>

The list is recognised only by the name of a file, so the filter is hard: a tool that is not named is better than an ordinary program named by mistake.
Kept: a bare file name (no path, no wildcard) that contains the name of its own tool, at least five letters, for a tool that the curated catalogue
(remote_access_tools.json) does not have and that is not an ordinary program; and the names of the table CHOSEN. Everything else is left out and printed with its reason.
The entries are untrusted text, read by the strict reader below, never by a YAML library. The same input gives the same bytes.
"""
import fnmatch
import json
import os
import re
import sys
import unicodedata

SOURCE = "https://github.com/magicsword-io/LOLRMM"
MAX_FILE = 8 * 1024 * 1024
MAX_NAME = 80            # the loader (RemoteAccessNames.cs) refuses a longer one
FILE = re.compile(r"[A-Za-z0-9][A-Za-z0-9 ._'+-]*\.exe\Z", re.I)
# names that say nothing about who made the program, and Windows' own: never enough, whatever the tool is called
COMMON = set("""agent client service server setup update updater upgrade helper launcher host remote install installer uninstall admin manager monitor viewer support
connect control desktop access tray core cloud backup network system windows microsoft monitoring console
ssh sshd mstsc msra quickassist psexec psexec64 psexesvc paexec winrshost wsmprovhost cmd powershell svchost explorer rundll32 dwm notepad""".split())
# ordinary programs, and tools whose main job is another one (security, inventory, private networks, tunnels, updates, help desk, files): the list has them because they can also reach a station
ORDINARY = set("""acroniscyberprotect adobeconnect aliwangwang auvik cloudflare cloudflaretunnel domotz duetdisplay esetremoteadministrator faronicscore faronicsdeploy
faronicsdeepfreeze faronicsinsight freshservice googledrive idrive invgate landesk mousewithoutborders mremoteng msp360 netbird ngrok ninitepro nvda ocsinventory openuem
parsec pcnow psexec putty rapid7 rdp2tcp remotedesktopplus royalapps royalts rport screenmeet sentinelrmm site24x7 splashtopbeta stifler syspectr tailscale tanium teleportconnect
manageengine manageengineservicedeskplus turbomeeting veyon visualstudiocode vscode webex winscp yandexdisk zerotier zoom""".split())

# file names that ordinary programs have too: a backup program, viewers of video recorders, clients for Remote Desktop
SHARED = {"iperius.exe", "netviewer.exe", "remoteview.exe", "rdclient.exe", "rdclientinstaller.exe"}

# File names that do not contain the name the list gives their tool (rserver3.exe is Radmin Server), or that the list gives only in a path or with a wildcard. Chosen by a person at the commit named in
# remote_access_names.json: only programs of remote access, only names that no other program is known to have; a name that others can have (rviewer.exe, remoteconsole.exe, intouch.exe) has no place here.
# A name that its entry no longer gives stops the script: somebody must read the entry again.
CHOSEN = {
    "alpemix.yaml": "alpemixservice.exe",
    "aweray.yaml": "awesun.exe",
    "centrastage_(now_datto).yaml": "aemagent.exe cagservice.exe",
    "comodo_rmm.yaml": "itsmagent.exe",
    "dameware.yaml": "dwrcs.exe dwrcst.exe",
    "fixme.yaml": "ticlientcore.exe tiexpertcore.exe",
    "fleetdeck.yaml": "fleetdeck-agent.exe fleetdeck_agent.exe fleetdeck_agent_svc.exe fleetdeck_commander_launcher.exe fleetdeck_commander_svc.exe fleetdeck_installer.exe",
    "getscreen.yaml": "getscreen-x86.exe",
    "gotomypc.yaml": "g2comm.exe g2tray.exe gopcsrv.exe",
    "goverlan.yaml": "goverrmc.exe govreachclient.exe govsrv.exe",
    "gxm.yaml": "gxm.agent.exe",
    "immybot.yaml": "immyagent.exe immyupdater.exe",
    "itarian.yaml": "comodoremotecontrol.exe",
    "litemanager.yaml": "lmnoipserver.exe romfusclient.exe romserver.exe",
    "lunixar.yaml": "lunixarremote.exe lunixarupdater.exe",
    "netmonitor.yaml": "nmep_agtconfig.exe nmep_ctrlagent.exe nmep_ctrlagentsvc.exe",
    "netop_remote_control_(impero_connect).yaml": "ngstw32.exe nhostsvc.exe nhstw32.exe nldrw32.exe",
    "nomachine.yaml": "nxservice.exe nxservice32.exe nxservice64.exe",
    "parallelsaccess.yaml": "prl_deskctl_agent.exe",
    "pcanywhere.yaml": "awhost32.exe awrem32.exe winaw32.exe",
    "pdq_connect.yaml": "pdq-connect-agent.exe",
    "ping32.yaml": "nsecrts.exe",
    "pulseway.yaml": "pcmonitorsrv.exe",
    "radmin.yaml": "rserver3.exe",
    "rdpwrap.yaml": "rdpconf.exe rdpwinst.exe",
    "remcos.yaml": "remcos.exe",
    "rudesktop.yaml": "rudesktop.exe",
    "setme_pro.yaml": "tinunattendedmodule.exe",
    "skyfex.yaml": "deskroll.exe deskrollua.exe",
    "sunlogin.yaml": "orayremoteservice.exe orayremoteshell.exe sunloginclient.exe",
    "syncro.yaml": "kabuto.service.runner.exe",
    "trustconnect.yaml": "docconnect.agent.exe",
    "unisystem.yaml": "unirmm.exe",
    "xeox.yaml": "xeox-agent_x64.exe xeox-agent_x86.exe xeox_service_windows.exe",
    "zecurit.yaml": "zecuritagentservice.exe zecuritremotetools.exe",
}
# Tools that their own entry does not describe as an honest product, known from attacks, with the words that say so. Words that are gone stop the script.
ATTACKS = {
    "light_rmm_agent.yaml": "no legitimate vendor or official distribution source was established",
    "remote_agent_agent.yaml": "is malicious custom Windows remote-management tooling",
    "rodexrmm.yaml": "tracks closer to the TrustConnect / fake-RMM-as-a-service pattern",
    "trustconnect.yaml": "is a commodity Remote Access Trojan distributed as Malware-as-a-Service",
}
# Tools known mainly from attacks although their own entry calls them only tools of administration, with those words: when an entry says something else, somebody must read it again.
# Remcos is sold as a program of remote control and is described as a trojan by, among others, MITRE ATT&CK (software S0332); Sorillus is described so by eSentire, Orange Cyberdefense and Abnormal.
UNSAID = {
    "remcos.yaml": "Remcos is a remote monitoring and management (RMM) tool. More information will be added as it becomes available.",
    "sorillus.yaml": "Sorillus is a remote monitoring and management (RMM) tool. More information will be added as it becomes available.",
}
NOT_TOLD = "numele fișierului nu spune unealta"


def letters(text):
    return re.sub(r"[^a-z]", "", text.lower())


def squeezed(text):
    return re.sub(r"[^a-z0-9]", "", text.lower())


def scalar(text, where):
    """A plain or quoted one-line value. What cannot be read surely stops the script: a name cut in half would be another name."""
    text = text.strip()
    if text[:1] in ("'", '"'):
        quote = text[0]
        inner = text[1:-1].replace("''", "'") if quote == "'" else text[1:-1]
        if len(text) < 2 or text[-1] != quote or quote == "'" and "'" in text[1:-1].replace("''", "") or quote == '"' and '"' in inner:
            raise SystemExit(f"{where}: valoare care nu se închide pe același rând")
        return inner
    return text


def read(path):
    """(name of the tool, the file names and paths it gives for its programs, its whole text on one line)."""
    if os.path.getsize(path) > MAX_FILE:
        raise SystemExit(f"{path}: prea mare")
    with open(path, encoding="utf-8", errors="strict", newline=None) as f:
        lines = f.read().split("\n")
    name, files, section, field = "", [], "", ""
    for number, line in enumerate(lines, 1):
        where = f"{path}:{number}"
        if "\t" in line[: len(line) - len(line.lstrip())]:
            raise SystemExit(f"{where}: tabulator la început de rând")
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        if line[0] not in " -":
            section, _, value = line.partition(":")
            field = ""
            if section == "Name":
                if name:
                    raise SystemExit(f"{where}: câmpul Name apare de două ori")
                name = scalar(value, where)
            continue
        if section != "Details":
            continue
        if (top := re.match(r" {2,4}([A-Za-z]+):", line)) and not line.lstrip().startswith("-"):
            field = top[1]
        elif field == "PEMetadata" and (pe := re.match(r"\s+(?:- )?(?:Filename|OriginalFileName):(.*)", line)):
            files.append(scalar(pe[1], where))
        elif field == "InstallationPaths" and line.lstrip().startswith("- "):
            files.append(scalar(line.lstrip()[2:], where))
    if not name:
        raise SystemExit(f"{path}: fără nume")
    return name, files, " ".join(" ".join(lines).split())


def names_of(tool):
    """The ways the name of a tool can be written in a file name: the whole of it and, when it is not a common word, its first word."""
    head = re.sub(r"\(.*?\)", "", tool).strip()
    first = re.split(r"[\s-]+", head)[0]
    return {squeezed(head)} | ({squeezed(first)} if squeezed(first) not in COMMON | {"distant", "instant", "level", "mobile", "pocket", "rocket"} else set())


def reason(file, tool, curated_files, curated_words):
    """Why this file name of this tool is left out, or ""."""
    if any(unicodedata.category(c)[0] == "C" for c in file) or len(file) > MAX_NAME:
        return "caractere ascunse sau nume prea lung"
    if "\\" in file or "/" in file:
        return "numai cu o cale"
    if any(c in file for c in "*?%<>|:"):
        return "cu metacaractere"
    if not FILE.match(file):
        return "nu este un nume de fișier .exe"
    if file.lower() in curated_files or squeezed(tool) in curated_words or any(w in squeezed(tool) for w in curated_words if len(w) >= 5):
        return "unealtă din catalogul propriu"
    base = file[:-4]
    if len(letters(base)) < 5:
        return "nume prea scurt"
    if squeezed(base) in COMMON or not [w for w in re.split(r"[^a-z]+", base.lower()) if w and w not in COMMON]:
        return "nume prea obișnuit"
    if file.lower() in SHARED:
        return "nume folosit și de programe obișnuite"
    if {squeezed(tool), *names_of(tool)} & ORDINARY:
        return "program obișnuit sau cu alt rost"
    if not any(len(letters(n)) >= 5 and n in squeezed(base) for n in names_of(tool)):
        return NOT_TOLD
    return ""


def given(name, files):
    """True when the entry gives this file name: as it is, at the end of a path, or by a wildcard with a name of its own (nxservice*.exe)."""
    ends = [re.split(r"[\\/]", f.strip())[-1].lower() for f in files]
    return any(e.endswith(".exe") and len(letters(e[:-4])) >= 5 and fnmatch.fnmatchcase(name, e) for e in ends)


def main(folder, commit, date, output, curated):
    if not re.fullmatch(r"[0-9a-f]{40}", commit) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", date):
        raise SystemExit("commit de 40 de cifre hexazecimale și data yyyy-mm-dd")
    with open(curated, encoding="utf-8") as f:
        catalogue = json.load(f)["tools"]
    curated_files = {x.lower() for t in catalogue for k in ("executables", "conditionalExecutables") for x in t.get(k, [])}
    curated_words = {squeezed(x) for t in catalogue for x in [t["name"], *t["aliases"]]}
    owner, left_out, marked = {}, {}, {"ATTACKS": set(), "UNSAID": set()}
    entries = sorted(f for f in os.listdir(folder) if f.endswith((".yaml", ".yml")))
    if gone := sorted((CHOSEN.keys() | ATTACKS.keys() | UNSAID.keys()) - set(entries)):
        raise SystemExit(f"intrări din tabelele CHOSEN, ATTACKS și UNSAID care nu mai sunt în listă: {', '.join(gone)}; citiți din nou tabelele")
    for entry in entries:
        tool, files, text = read(os.path.join(folder, entry))
        chosen = CHOSEN.get(entry, "").split()
        for file in chosen:
            if not given(file, files) or reason(file, tool, curated_files, curated_words) not in ("", NOT_TOLD):
                raise SystemExit(f"{entry}: numele {file} din tabelul CHOSEN nu mai este în intrare sau nu mai poate fi folosit; citiți din nou intrarea")
            owner.setdefault(file, []).append(tool)
        for table, words in (("ATTACKS", ATTACKS), ("UNSAID", UNSAID)):
            if entry in words:
                if words[entry] not in text:
                    raise SystemExit(f"{entry}: descrierea nu mai spune „{words[entry]}” (tabelul {table}); citiți din nou intrarea")
                marked[table].add(tool)
        if any(unicodedata.category(c)[0] == "C" for c in tool) or len(tool) > MAX_NAME:
            left_out.setdefault("caractere ascunse sau nume prea lung", set()).add(entry)
            continue
        for file in sorted({x.strip() for x in files if x.strip().lower() not in chosen} - {""}, key=str.lower):
            if why := reason(file, tool, curated_files, curated_words):
                left_out.setdefault(why, set()).add(f"{tool}: {file[:MAX_NAME]}")
            else:
                owner.setdefault(file.lower(), []).append(tool)
    # one file name, one tool: under several names of a tool the shortest is kept
    tools = {}
    for file, named in owner.items():
        tools.setdefault(min(named, key=lambda n: (len(n), n)), []).append(file)
    if lost := sorted((marked["ATTACKS"] | marked["UNSAID"]) - tools.keys()):
        raise SystemExit(f"unelte din tabelele ATTACKS și UNSAID fără niciun fișier recunoscut: {', '.join(lost)}; citiți din nou intrările")
    data = {
        "_comment": "REMOTE-TOOL-LISTED: programs of the public list LOLRMM (remote access and remote administration tools) that the curated catalogue remote_access_tools.json does not have, "
                    "recognised only by file name; knownFromAttacks = tools that their own entry does not describe as an honest product; knownFromAttacksNotInList = tools known mainly from attacks, "
                    "about which their entry says nothing of it. "
                    "Made by eng/data/New-RemoteAccessNames.py, not written by hand. Licence and notice: THIRD_PARTY_NOTICES.md.",
        "source": SOURCE, "commit": commit, "date": date, "licence": "Apache-2.0",
        "tools": {t: sorted(tools[t]) for t in sorted(tools, key=lambda t: (t.lower(), t))},
        "knownFromAttacks": sorted(marked["ATTACKS"], key=lambda t: (t.lower(), t)),
        "knownFromAttacksNotInList": sorted(marked["UNSAID"], key=lambda t: (t.lower(), t)),
    }
    with open(output, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(data, ensure_ascii=False, indent=0, separators=(",", ":")) + "\n")
    for why in sorted(left_out):
        print(f"lăsat afară, {why} ({len(left_out[why])}): " + "; ".join(sorted(left_out[why], key=str.lower)))
    print(f"scrise: {len(tools)} unelte, {len(owner)} nume de fișiere; lăsate afară: {sum(map(len, left_out.values()))}")


if __name__ == "__main__":
    if len(sys.argv) != 6:
        raise SystemExit(__doc__)
    main(*sys.argv[1:])
