using System.Text;
using LogAnalyzer.Dfir.Windows.Investigation;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>What the seller receives: the evidence to import, the finished case, its report, the media register and a note saying what it all is.</summary>
internal static class DemoPackage
{
    public const string NoteName = "CITITI-MA.txt";
    public const string ReportName = "raport-demonstratie-date-sintetice.pdf";

    public static readonly string Note = string.Join("\r\n",
        "PACHET DE DEMONSTRAȚIE – DATE SINTETICE",
        "",
        "Tot ce se află în acest folder este inventat: stația STATIE-DEMO, utilizatorul operator.demo, suporturile, fișierele, adresele și numele de internet.",
        "Nu provine de la nicio persoană, instituție sau calculator real. Este doar pentru prezentarea aplicației.",
        "Nu conține programe: „programele” din poveste există doar ca nume în urme.",
        "",
        "Ce conține:",
        "  probe\\                              probele de importat în aplicație (pagina „Investigație completă”)",
        "  " + DemoEvidence.RegisterFileName + "   registrul de medii al poveștii (nu este probă; nu se importă ca probă)",
        "  caz\\" + DemoCase.CaseId + "\\   un caz gata analizat (butonul „Deschide un caz existent…”)",
        "  " + ReportName + "  raportul cazului de mai sus",
        "",
        "În cazul gata făcut, evenimentele de jurnal Windows nu vin din fișiere .evtx, ci din două fișiere JSON cu „DATE-SINTETICE” în nume.",
        "De aceea textele din caz și din raport care pomenesc EVTX sau comanda Get-WinEvent nu se pot verifica pe aceste două fișiere.",
        "",
        "Nu îl amestecați cu cazuri reale: folosiți un calculator fără date reale și nu importați aceste probe într-un caz al unui client.",
        "Nu îl lăsați la client și nu îl puneți în pachetul de instalare.",
        "",
        "Ștergere: închideți aplicația, ștergeți acest folder și cazurile de demonstrație din %LOCALAPPDATA%\\LogAnalyzer\\Cases",
        "(cele create de dumneavoastră din folderul „probe” și copia cazului „" + DemoCase.CaseId + "”, dacă ați copiat-o acolo).",
        "Ștergeți apoi din registrul de medii rândul DEMO-MED-001.",
        "");

    /// <summary>Writes the whole package into an empty (or new) folder.</summary>
    public static InvestigationResult Write(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("Folderul demonstrației trebuie să fie gol: " + folder);
        var result = DemoCase.Write(folder);
        File.WriteAllText(Path.Combine(folder, NoteName), Note, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(folder, DemoEvidence.RegisterFileName), DemoEvidence.RegisterCsv(), new UTF8Encoding(true));
        InvestigationReportPdf.Write(result, Path.Combine(folder, ReportName), S.Marking);
        return result;
    }
}
