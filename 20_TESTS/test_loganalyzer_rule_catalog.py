"""Every finding rule id emitted by LogAnalyzer's C# code has an entry in the finding-contract catalog (stage 2, WP2).

A rule that is not in `RuleContracts.cs` would get no limitations, missing evidence or next steps; this keeps the catalog
in step with the producers (Correlation, LiveStateAnalyzer, ProcessContainmentService, PolicyTimeline)."""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "02_PRODUCT/projects/workspaces/loganalyzer-dfir"
ANALYSIS = ROOT / "LogAnalyzer.Dfir.Core/Analysis"
PRODUCERS = [
    ANALYSIS / "Correlation.cs",
    ROOT / "LogAnalyzer.Dfir.Windows/Investigation/InvestigationPipeline.cs",
    ANALYSIS / "PolicyTimeline.cs",
    *sorted(ANALYSIS.glob("Wp11Rules*.cs")),
    *sorted(ANALYSIS.glob("Wp14Rules*.cs")),
    *sorted(ANALYSIS.glob("SequenceRules*.cs")),
    *sorted(ANALYSIS.glob("Deletions*.cs")),
    ANALYSIS / "RulePatterns.cs",
    ANALYSIS / "BitLockerAudit.cs",
    ANALYSIS / "WindowsUpdateAudit.cs",
    ANALYSIS / "HostsFileRules.cs",
    ANALYSIS / "KnownDriverFindings.cs",
    ROOT / "LogAnalyzer.Response/Containment/ProcessContainmentService.cs",
]
CATALOG = ANALYSIS / "RuleContracts.cs"
RULE = r'[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+'
ID = re.compile(rf'"({RULE})"')
CLASS = re.compile(r"\bclass (\w+)")
CONSTANT = re.compile(rf'\b(\w+) = "({RULE})"')
# A finding says its rule after `RuleId = `, or a shared helper that takes the context first builds it and the id is an argument. In both places the id is a text or the name of a constant.
HELPER = r"\b(?:Net|Chan|Plain|Build)\(c, |\bNotEvaluated\(c\.NextId\(\), "
HELPER_TEXT = re.compile(rf'(?:{HELPER})"({RULE})"')
NAMED = re.compile(rf"(?:\bRuleId = |{HELPER})([A-Za-z_][\w.]*)")


def lines_with_class(path):
    """Each line of a file with the class it stands in: a constant is known by its class, and one class can be written in several files."""
    owner = None
    for line in path.read_text(encoding="utf-8").splitlines():
        if (found := CLASS.search(line)) and not line.lstrip().startswith("//"):
            owner = found.group(1)
        yield owner, line


def rule_constants():
    return {(owner, name): rule for path in ANALYSIS.glob("*.cs") for owner, line in lines_with_class(path) if "const string" in line for name, rule in CONSTANT.findall(line)}


def rule_of(name, owner, constants):
    """The rule behind the name of a constant, `Rule` or `Class.Rule`; None for a parameter or a local, which holds what a caller gives."""
    return constants.get(tuple(name.split(".")[-2:]) if "." in name else (owner, name))


def emitted_rule_ids():
    """The ids that reach a finding. A constant that no finding uses does not count as emitted."""
    constants, ids = rule_constants(), set()
    for path in PRODUCERS:
        for owner, line in lines_with_class(path):
            if "RuleId = " in line:
                ids.update(ID.findall(line.split("RuleId = ", 1)[1]))
            ids.update(HELPER_TEXT.findall(line))
            ids.update(rule for name in NAMED.findall(line) if (rule := rule_of(name, owner, constants)))
    return ids


def catalog_rule_ids():
    constants, text = rule_constants(), CATALOG.read_text(encoding="utf-8")
    named = {rule_of(name, "RuleContracts", constants) for name in re.findall(r"\b(?:R|RF)\(([A-Za-z_][\w.]*),", text)} - {None}
    return set(re.findall(rf'\b(?:R|RF)\("({RULE})"', text)) | named


def test_every_emitted_rule_has_a_contract_entry():
    emitted, cataloged = emitted_rule_ids(), catalog_rule_ids()
    assert len(emitted) >= 25, emitted
    assert not (emitted - cataloged), f"rules without a contract entry: {sorted(emitted - cataloged)}"


def test_catalog_has_no_dead_entries():
    emitted, cataloged = emitted_rule_ids(), catalog_rule_ids()
    assert not (cataloged - emitted), f"catalog entries no producer emits: {sorted(cataloged - emitted)}"


def test_sequence_rules_have_a_production_consumer():
    """Global Production-Consumer Rule: the WP14b sequence rules are called by the investigation pipeline, not only by tests."""
    pipeline = (ROOT / "LogAnalyzer.Dfir.Windows/Investigation/InvestigationPipeline.cs").read_text(encoding="utf-8")
    assert "SequenceRules.Run(" in pipeline
