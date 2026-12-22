using System.Collections.Generic;

namespace LogAnalyzer.UI.Services
{
    /// <summary>One shortcut of the main window: how it is written for a person, what it does, and the binding of MainWindow.xaml it stands for.</summary>
    public sealed record KeyboardShortcut(string Keys, string Does, string Key, string Modifiers = "");

    /// <summary>The list of „Setări” → „Scurtături de la tastatură” and of the user guide. A test compares it with the bindings of the window and with <see cref="Views.Controls.PageShortcuts"/>, so it can neither promise nor hide one.</summary>
    public static class KeyboardShortcuts
    {
        public const string ControlNote = "Ultimele patru sunt pentru stațiile cu rol de control; pe celelalte nu pornesc nimic, iar motivul apare pe „Acasă”.";

        public static IReadOnlyList<KeyboardShortcut> All { get; } =
        [
            new("Ctrl + K", "Salt rapid la o pagină: scrieți o parte din nume, Enter deschide prima pagină găsită.", "K", "Control"),
            new("Esc", "Închide saltul rapid.", "Escape"),
            new("Ctrl + ,", "Deschide „Setări”.", "OemComma", "Control"),
            new("F1", "Deschide „Ce înseamnă?”, explicația termenilor.", "F1"),
            new("F5", "Reîncarcă pagina, unde pagina are butonul „Reîncarcă” sau „Reîmprospătează”.", "F5"),
            new("Ctrl + F", "Mută cursorul în câmpul de filtrare al paginii; unde nu există, în căutarea din antet.", "F", "Control"),
            new("Ctrl + Enter", "Face controlul stației cu opțiunile obișnuite; rezultatul apare pe „Acasă”.", "Enter", "Control"),
            new("Ctrl + O", "Deschide raportul controlului făcut.", "O", "Control"),
            new("Ctrl + Shift + S", "Semnează raportul ca ofițer; Windows cere PIN-ul cardului.", "S", "Control+Shift"),
            new("Ctrl + E", "Exportă pentru ofițer raportul și jurnalul.", "E", "Control"),
        ];
    }
}
