#!/usr/bin/env python3
"""Makes LogAnalyzer.Dfir.Core/Analysis/Data/known_drivers.json from the folder yaml/ of https://github.com/magicsword-io/LOLDrivers (Apache-2.0).

    python3 -I New-KnownDrivers.py <folder yaml> <commit> <commit date, yyyy-mm-dd> <output .json>

Extract only the folder yaml/ and LICENSE of the project's archive: it also holds real drivers. The entries are untrusted text. They are read by the
strict reader below, never by a YAML library: only the few fields needed, only written as the project writes them; what is not understood stops the
script. An entry with an impossible fingerprint or name is left out and named on the screen. The same input gives the same bytes.

The category of an entry is that of the project, except for the few of CORRECTIONS: the finding of the application says about them both what the list files them as and what it writes about them.
"""
import json
import os
import re
import sys
import unicodedata

SOURCE = "https://github.com/magicsword-io/LOLDrivers"
MAX_FILE = 8 * 1024 * 1024
MAX_NAME = 80            # the loader (KnownDrivers.cs) refuses a longer one
EMPTY = {"da39a3ee5e6b4b0d3255bfef95601890afd80709", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"}
KINDS = {"vulnerable driver": "vulnerable", "malicious": "malicious"}
# Entries whose own description says something else than their category. Read by a person at the commit named in known_drivers.json. For each id: the category in the project, the number of
# its files, what the driver is, why. An entry that is gone, or that has another category or another number of files, stops the script: somebody must read it again.
# A real product abused in attacks stays vulnerable; malicious is only what the description itself calls malware, or names only as something that the tools of attackers bring.
CORRECTIONS = {
    "45a31a17-f78d-48ec-beba-74f6bfc5f96e": ("malicious", 3, "legitimate", "WinDivert 2.2: a library that captures and filters network packets; the entry cites it as a legitimate driver that is borrowed"),
    "7ce8fb06-46eb-4f4f-90d5-5518a6561f15": ("malicious", 2, "legitimate", "GMER: an application that detects and removes rootkits"),
    "651d1cdc-3e13-405f-b8b3-65cc70cef5a8": ("vulnerable driver", 2, "legitimate", "Teramind: records keys and the screen for supervision; no fault is described, only its use by attackers"),
    "ddf661c0-7dfc-4c26-89c5-00cd6a81a139": ("malicious", 2, "vulnerable", "the driver of a game with a hole (CVE-2022-42046); nothing about attackers"),
    "0144dbef-1da8-406c-8e35-7afee57dc471": ("vulnerable driver", 1, "malicious", "ABYSSWORKER: a malicious driver of the Medusa ransomware, which poses as CrowdStrike's"),
    "9974b134-7fee-4c7a-9b0d-38b3b2d7e957": ("vulnerable driver", 1, "malicious", "ABYSSWORKER, as above"),
    "bd6490c2-20ea-441e-803c-bc3b957dae4c": ("vulnerable driver", 1, "malicious", "ABYSSWORKER, as above"),
    "c95a796a-a8f6-4cfa-bc42-4936ecb59091": ("vulnerable driver", 1, "malicious", "ABYSSWORKER, as above"),
    "ca6455d1-b06e-496c-be33-f89c41b27540": ("vulnerable driver", 1, "malicious", "ABYSSWORKER, as above"),
    "fd6c52b1-aeaa-4d89-8051-91acc68c3270": ("vulnerable driver", 1, "malicious", "ABYSSWORKER, as above"),
    "85f8ad5b-c5aa-468b-99f3-4b0aacfaa724": ("vulnerable driver", 1, "malicious", "the malicious driver of an EDR killer, signed with a stolen certificate (Sophos, 6 August 2025)"),
    "8e673a36-4f16-4f4c-acf7-ca95bc586384": ("vulnerable driver", 1, "malicious", "the malicious driver of an EDR killer, as above"),
    "9c4e45c8-8f99-40b4-bb73-2e1cfa813034": ("vulnerable driver", 1, "malicious", "the malicious driver of an EDR killer, as above"),
    "c7f76931-e24c-4d94-9e1f-5a083da581b4": ("vulnerable driver", 1, "malicious", "malware that stops the antivirus, related to BURNTCIGAR"),
    "abcd2c10-1078-4cf9-b320-04ca38d22f98": ("vulnerable driver", 1, "malicious", "Chaos-Rootkit: a rootkit that hides processes"),
    "de62baae-872d-4e9a-b6d9-b0ac99854c66": ("vulnerable driver", 1, "malicious", "Chaos-Rootkit, as above"),
    "7cee2ce8-7881-4a9a-bb18-61587c95f4a2": ("vulnerable driver", 8, "malicious", "DcProtect, bundled with the application DrvCeo: a set of rootkits, with malicious functionality"),
    "cb9f4425-66de-4371-a3df-3aeec1fda65c": ("vulnerable driver", 3, "malicious", "dropped by the tools of Black Basta (ransomware); no product is named as its origin"),
}
# the groups of the output, in order: the category in the project, then what the description says when it is something else
GROUPS = ("vulnerable", "vulnerableUnverified", "vulnerableDescribedMalicious", "vulnerableDescribedLegitimate",
          "malicious", "maliciousUnverified", "maliciousDescribedVulnerable", "maliciousDescribedLegitimate")
KEY = re.compile(r"([A-Za-z][A-Za-z0-9_]*):(?: (.*))?\Z")
HASHLIKE = re.compile(r"(?:[0-9a-f]{32}|[0-9a-f]{40}|[0-9a-f]{64})(?:\.[a-z0-9]{1,4})?\Z", re.I)


class Refused(Exception):
    """One sample cannot be used; the message says why."""


def scalar(text):
    """A plain or quoted one-line value, always as text: a fingerprint made only of digits is not a number."""
    text = (text or "").strip()
    if text[:1] == "'":
        if len(text) < 2 or text[-1] != "'" or "'" in text[1:-1].replace("''", ""):
            raise Refused("valoare care nu se închide pe același rând")
        return text[1:-1].replace("''", "'")
    if text[:1] == '"':
        if len(text) < 2 or text[-1] != '"' or '"' in text[1:-1] or "\\" in text:
            raise Refused("valoare cu ghilimele care nu poate fi citită sigur")
        return text[1:-1]
    if text[:1] and text[0] in "|>&*!%@`{[#" or " #" in text:
        raise Refused("fel de valoare neașteptat")
    return text


def read(path):
    """(top-level values, tags, samples); a sample is the dictionary of the raw texts at its own indentation, plus the mark of a context-only one."""
    if os.path.getsize(path) > MAX_FILE:
        raise SystemExit(f"{path}: prea mare")
    with open(path, encoding="utf-8", errors="strict", newline=None) as f:
        lines = f.read().split("\n")
    top, tags, samples = {}, [], []
    section, dash, sample = "", -1, None
    for number, line in enumerate(lines, 1):
        if "\t" in line[: len(line) - len(line.lstrip())]:
            raise SystemExit(f"{path}:{number}: tabulator la început de rând")
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        if line[0] not in " -":
            key = KEY.match(line)
            if key is None:
                raise SystemExit(f"{path}:{number}: rând neînțeles")
            section, dash, sample = key[1], -1, None
            if section in top:
                raise SystemExit(f"{path}:{number}: câmpul {section} apare de două ori")
            top[section] = key[2] or ""
            continue
        indent = len(line) - len(line.lstrip(" "))
        if section == "Tags" and line.lstrip().startswith("- "):
            tags.append(line.lstrip()[2:])
        if section != "KnownVulnerableSamples":
            continue
        body = line[indent:]
        if body.startswith("- ") and dash in (-1, indent):
            dash, sample = indent, {}
            samples.append(sample)
            inner = body[2:].lstrip(" ")
            sample["_at"] = len(line) - len(inner)
            indent, body = sample["_at"], inner
        if sample is None or indent <= dash:
            raise SystemExit(f"{path}:{number}: rând neînțeles în lista de fișiere")
        if body.startswith("DetectionScope:"):
            sample["_scope"] = body.partition(":")[2]
        if indent != sample["_at"] or body.startswith("- "):   # deeper, or the rows of a list held by a field: not needed
            continue
        key = KEY.match(body)
        if key is None:
            raise SystemExit(f"{path}:{number}: rând neînțeles în lista de fișiere")
        if key[1] in sample:
            raise SystemExit(f"{path}:{number}: câmpul {key[1]} apare de două ori")
        sample[key[1]] = key[2] or ""
    return top, tags, samples


def fingerprint(sample, field, length):
    value = scalar(sample.get(field, "")).lower()
    if not value:
        return ""
    if not re.fullmatch(rf"[0-9a-f]{{{length}}}", value):
        raise Refused(f"{field} nu are {length} de cifre hexazecimale")
    if value in EMPTY or not value.strip("0"):
        raise Refused(f"{field} este al unui fișier gol")
    return value


def name_of(sample, tags):
    """The file name of the sample, "" when the project gives none; a name that is only a fingerprint says nothing, so the next one is taken."""
    named = []
    for text in [sample.get("Filename", ""), sample.get("OriginalFilename", ""), *tags]:
        value = scalar(text).strip()
        if len(value) > MAX_NAME or any(unicodedata.category(c)[0] == "C" for c in value):
            raise Refused("nume cu caractere ascunse sau prea lung")
        value = re.split(r"[\\/]", value)[-1]
        if value and not HASHLIKE.match(value):
            named.append(value)
    return next((n for n in named if n.lower().endswith(".sys")), named[0] if named else "")


def main(folder, commit, date, output):
    if not re.fullmatch(r"[0-9a-f]{40}", commit) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", date):
        raise SystemExit("commit de 40 de cifre hexazecimale și data yyyy-mm-dd")
    found, left_out, no_print, context, corrected = [], [], 0, 0, set()
    for file in sorted(f for f in os.listdir(folder) if f.endswith((".yaml", ".yml"))):
        top, tags, samples = read(os.path.join(folder, file))
        kind = KINDS.get(scalar(top.get("Category")))
        verified = {"TRUE": True, "FALSE": False}.get(scalar(top.get("Verified")).upper())
        if kind is None or verified is None:
            raise SystemExit(f"{file}: Category sau Verified cu o valoare necunoscută")
        group = kind if verified else kind + "Unverified"
        if correction := CORRECTIONS.get(entry := file.rpartition(".")[0]):
            category, number, meant, reason = correction
            if (kind, len(samples), verified) != (KINDS[category], number, True):
                raise SystemExit(f"{file}: categoria, numărul de fișiere sau verificarea nu mai sunt cele din tabelul CORRECTIONS („{reason}”); citiți din nou intrarea")
            corrected.add(entry)
            group, kind = f"{kind}Described{meant.capitalize()}", meant
        for sample in samples:
            try:
                if "DetectionScope" in top or "_scope" in sample:   # „context-only”: the project keeps it for research and says not to detect with it
                    context += 1
                    continue
                sha1, sha256 = fingerprint(sample, "SHA1", 40), fingerprint(sample, "SHA256", 64)
                if not sha1 and not sha256:
                    no_print += 1
                    continue
                found.append((name_of(sample, tags), group, kind, verified, sha1, sha256))
            except Refused as why:
                left_out.append(f"{file}: {why}")
    if gone := sorted(CORRECTIONS.keys() - corrected):
        raise SystemExit(f"intrări din tabelul CORRECTIONS care nu mai sunt în listă: {', '.join(gone)}; citiți din nou tabelul")
    # one file, one row: the same file under two names keeps the first name (a verified entry before an unverified one); two kinds for one file contradict each other
    kinds = {}
    for _, _, kind, _, sha1, sha256 in found:
        for h in filter(None, (sha1, sha256)):
            kinds.setdefault(h, set()).add(kind)
    rows, partner, taken = {}, {}, 0
    for name, group, _, _, sha1, sha256 in sorted(found, key=lambda r: (not r[3], r[0].lower(), r[0], r[1], r[4], r[5])):
        known = [h for h in (sha1, sha256) if h]
        if any(len(kinds[h]) > 1 for h in known):
            left_out.append(f"{name}: aceeași amprentă la drivere de feluri diferite ({', '.join(sorted(set().union(*(kinds[h] for h in known))))})")
            continue
        if any(h in partner for h in known):
            taken += 1
            if any(partner.get(h, (sha1, sha256)) != (sha1, sha256) for h in known):
                left_out.append(f"{name}: amprentă deja scrisă, cu altă pereche SHA-1 / SHA-256")
            continue
        for h in known:
            partner[h] = (sha1, sha256)
        rows.setdefault(group, {}).setdefault(name, []).append(" ".join(known))
    # names that differ only by the case of the letters are one name
    for group in rows.values():
        first = {}
        for name in sorted(group, key=lambda n: (n.lower(), n)):
            if (keep := first.setdefault(name.lower(), name)) != name:
                group[keep].extend(group.pop(name))
    data = {
        "_comment": "DRIVER-KNOWN-VULNERABLE / DRIVER-KNOWN-MALICIOUS / DRIVER-KNOWN-DUAL-USE: the fingerprints (SHA-1, SHA-256) of the drivers in the public list LOLDrivers. Made by "
                    "eng/data/New-KnownDrivers.py from the entries of the project, not written by hand; Unverified = the project itself marks the entry as not verified; "
                    "Described... = the project files the entry under the first word, its own description says the second (table CORRECTIONS of the script). "
                    "Licence and notice: THIRD_PARTY_NOTICES.md.",
        "source": SOURCE, "commit": commit, "date": date, "licence": "Apache-2.0",
        **{k: {n: sorted(v) for n, v in sorted(rows.get(k, {}).items(), key=lambda x: (x[0].lower(), x[0]))}
           for k in GROUPS},
    }
    with open(output, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(data, ensure_ascii=False, indent=0, separators=(",", ":")) + "\n")
    for line in sorted(left_out):
        print("lăsat afară:", line)
    files = {k: sum(len(v) for v in data[k].values()) for k in GROUPS}
    print(f"scrise: {files}; fără amprentă SHA-1 sau SHA-256: {no_print}; numai pentru context, după proiect: {context}; același fișier de mai multe ori: {taken}; lăsate afară: {len(left_out)}")


if __name__ == "__main__":
    if len(sys.argv) != 5:
        raise SystemExit(__doc__)
    main(*sys.argv[1:])
