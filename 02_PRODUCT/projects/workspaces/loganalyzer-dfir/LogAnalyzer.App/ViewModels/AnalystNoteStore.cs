using System;
using System.IO;
using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The notes drawer writes to the open case through <see cref="CaseWorkflow.AddNote"/> (chained log, sealed in the case audit). The text stays in
    /// the box unless the write succeeded. The case report does not print these notes.
    /// </summary>
    internal static class AnalystNoteStore
    {
        public const string NoOpenCase = "Niciun caz deschis";

        public static string Describe(CaseWorkspace? ws)
        {
            if (ws is null) return NoOpenCase;
            var name = $"{ws.Info.Name} ({ws.Info.CaseId})";
            try
            {
                var s = new CaseWorkflow(ws).Load();
                var stage = s.Chain switch
                {
                    { Status: ChainStatus.Broken } => "jurnalul fluxului de lucru este compromis",
                    null => "flux de lucru nepornit",
                    _ => "etapa: " + CaseWorkflow.Label(s.Stage),
                };
                return $"{name} · {stage}" + (ws.IsReadOnly ? " · doar citire" : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return $"{name} · etapa nu a putut fi citită";
            }
        }

        /// <summary>
        /// Saves <paramref name="text"/> in the open case. <paramref name="startedIn"/> is the case that was open when the text was started: when another
        /// case is open now, the first press only says so, so a note never lands in the wrong case unnoticed.
        /// </summary>
        public static (bool Saved, string Message) Save(CaseWorkspace? ws, string actor, string text, ref string startedIn)
        {
            if (ws is null) return (false, "Nota nu a fost salvată: deschideți sau creați un caz în pagina Investigație. Textul rămâne aici.");
            if (string.IsNullOrWhiteSpace(text)) return (false, "Nota este goală: nu s-a salvat nimic.");
            var id = ws.Info.CaseId;
            if (startedIn.Length > 0 && startedIn != id)
            {
                var before = startedIn;
                startedIn = id;
                return (false, $"Nota a fost începută în cazul {before}, iar acum este deschis cazul {id}. Nu s-a salvat. Apăsați din nou pentru a o salva în cazul {id}.");
            }
            try
            {
                var r = new CaseWorkflow(ws).AddNote(actor, text);
                return r.Ok
                    ? (true, $"Nota a fost salvată în jurnalul cazului {id}.")
                    : (false, $"Nota nu a fost salvată: {r.Reason}. Textul rămâne aici. Participanții se adaugă în pagina Investigație, fila „Flux de lucru”.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            {
                return (false, "Nota nu a fost salvată: jurnalul cazului nu a putut fi scris (" + ErrorText.Of(ex).TrimEnd('.') + "). Textul rămâne aici.");
            }
        }
    }
}
