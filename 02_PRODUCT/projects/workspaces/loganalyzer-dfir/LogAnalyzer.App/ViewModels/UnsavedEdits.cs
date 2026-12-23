using CommunityToolkit.Mvvm.Input;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>A page where something typed can be lost: the window asks before it closes.</summary>
    public interface IUnsavedEdits
    {
        /// <summary>The name of the page with unsaved changes; null = everything typed is saved.</summary>
        string? UnsavedName { get; }
    }

    /// <summary>A page whose table rows are deleted with a question („Șterge rândul”, the Delete key).</summary>
    public interface IRowDeletion
    {
        IRelayCommand<object?> DeleteRowCommand { get; }
        /// <summary>The page came on screen.</summary>
        void PageShown() { }
    }

    internal static class UnsavedEdits
    {
        public static bool Ask(string question) =>
            System.Windows.MessageBox.Show(question, "LogAnalyzer", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes;

        /// <summary>One sentence naming the pages; null = nothing to lose.</summary>
        public static string? Sentence(params IUnsavedEdits?[] pages)
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (var p in pages) if (p?.UnsavedName is { } n) names.Add(n);
            return names.Count == 0 ? null : "Există modificări nesalvate în: " + string.Join("; ", names) + ". Dacă închideți acum, se pierd.";
        }
    }
}
