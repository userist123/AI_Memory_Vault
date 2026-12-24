using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What a person loses who closes the window now.</summary>
    public partial class MainViewModel
    {
        /// <summary>What runs and what was typed and not saved; null = neither, and the window closes without a question.</summary>
        internal string? LostByClosing()
        {
            var work = LostByClosing(IsLoading, StationControl.IsBusy, Investigation.IsBusy || CollectAllState.Instance.IsRunning, IsCollectionRunning);
            var typed = UnsavedEdits.Sentence([UsersRegister, MediaRegister, ProcedureProfile, .. StationControl.OpenedRegisters]);
            return work is null ? typed : typed is null ? work : work + " " + typed;
        }

        internal static string? LostByClosing(bool import, bool control, bool collection, bool script) =>
            import ? "Se încarcă fișiere: ce nu s-a citit până acum va lipsi din pagini și din rapoarte până când le încărcați din nou."
            : control ? "Controlul stației nu s-a terminat: tot ce a verificat până acum se pierde și controlul trebuie luat de la început."
            : collection ? "Colectarea sau analiza cazului nu s-a terminat: cazul rămâne pe disc neterminat, fără rezultate, și trebuie luată de la început."
            : script ? "Colectarea datelor nu s-a terminat: fișierele ei pot rămâne incomplete și trebuie luată de la început."
            : null;
    }
}
