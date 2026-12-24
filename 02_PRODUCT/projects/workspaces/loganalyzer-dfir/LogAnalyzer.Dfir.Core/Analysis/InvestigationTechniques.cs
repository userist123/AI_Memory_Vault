namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The MITRE ATT&amp;CK techniques that the rules of the full investigation can put on a finding or on an anti-forensic check. The coverage line of the MITRE
/// page used to count only the Sigma / YARA catalog, so it said that a technique had no rule while the investigation had one. A test keeps this list equal to
/// the sources of the rules.
/// </summary>
public static class InvestigationTechniques
{
    public static IReadOnlyList<string> All { get; } =
    [
        "T1014", "T1021.001", "T1021.002", "T1021.004", "T1021.006", "T1027", "T1036.003", "T1036.005", "T1036.007", "T1041", "T1046",
        "T1052", "T1052.001", "T1053.005", "T1055", "T1059.001", "T1068", "T1070", "T1070.001", "T1070.004", "T1070.006", "T1070.009",
        "T1071", "T1071.004", "T1074", "T1078", "T1082", "T1087.002", "T1091", "T1098", "T1110", "T1110.003",
        "T1112", "T1127.001", "T1133", "T1135", "T1136", "T1200", "T1204.002", "T1204.004", "T1218", "T1219",
        "T1222.001", "T1485", "T1490", "T1543.003", "T1546.003", "T1546.012", "T1547.001", "T1547.004", "T1557.001", "T1558.003", "T1558.004",
        "T1562.001", "T1562.002", "T1562.004", "T1564.004", "T1565.001", "T1569.002", "T1574.009", "T1599", "T1649",
    ];
}
