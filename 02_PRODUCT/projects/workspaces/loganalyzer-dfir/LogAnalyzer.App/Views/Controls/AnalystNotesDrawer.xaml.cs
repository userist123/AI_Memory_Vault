using System.Windows.Controls;

namespace LogAnalyzer.UI.Views.Controls
{
    public partial class AnalystNotesDrawer : UserControl
    {
        public AnalystNotesDrawer()
        {
            InitializeComponent();
            // T12-19: the focus stayed on the button of the header, outside the panel, where Escape is not heard. Later: the box is laid out only after the panel is shown.
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) Dispatcher.BeginInvoke(new System.Action(() => NoteBox.Focus()), System.Windows.Threading.DispatcherPriority.Input);
            };
        }
    }
}