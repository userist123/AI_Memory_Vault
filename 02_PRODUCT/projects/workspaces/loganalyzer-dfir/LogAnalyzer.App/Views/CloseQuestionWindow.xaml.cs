using System.Windows;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Asked when the main window is closed while something runs. „Nu închide” is the answer of Enter, of Esc and of the X.</summary>
    public partial class CloseQuestionWindow : Window
    {
        private CloseQuestionWindow(string lost)
        {
            InitializeComponent();
            Lost.Text = lost;
            Loaded += (_, _) => StayButton.Focus();
        }

        /// <summary>True = close anyway.</summary>
        internal static bool Ask(Window owner, string lost) => new CloseQuestionWindow(lost) { Owner = owner }.ShowDialog() == true;

        private void OnClose(object sender, RoutedEventArgs e) => DialogResult = true;
        private void OnStay(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
