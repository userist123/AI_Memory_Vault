using System.Text;
using LogAnalyzer.Dfir.Windows.Investigation;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>What the seller receives: the evidence to import, the finished case, its report and a note saying what it all is.</summary>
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
        "  caz\\" + DemoCase.CaseId + "\\   un caz gata analizat (se deschide din „Cazuri recente” sau „Deschide un control anterior”)",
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
        "");

    /// <summary>Writes the whole package into an empty (or new) folder.</summary>
    public static InvestigationResult Write(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("Folderul demonstrației trebuie să fie gol: " + folder);
        using var operatorSession = DemoCase.SignedIn(folder);
        var result = DemoCase.Write(folder);
        File.WriteAllText(Path.Combine(folder, NoteName), Note, new UTF8Encoding(true));
        // the demonstration is of the edition for isolated stations, which has no AI module: the report is the one it prints
        LogAnalyzer.Dfir.AI.AiValidationText.ModuleHere.Value = false;
        try { InvestigationReportPdf.Write(result, Path.Combine(folder, ReportName), S.Marking); }
        finally { LogAnalyzer.Dfir.AI.AiValidationText.ModuleHere.Value = null; }
        return result;
    }
}
