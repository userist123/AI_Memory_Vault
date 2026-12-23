using System.Windows;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    public partial class MainWindow : Window
    {
        /// <summary>„Despre și licență”: module, version, signature check, licence and Hardware ID, with renewal at any time.</summary>
        private void About_Click(object sender, RoutedEventArgs e) => ShowAbout();

        /// <summary>Also opened from „Setări”.</summary>
        internal void ShowAbout()
        {
            if (LogAnalyzer.UI.AppComposition.ServiceProvider?.GetService(typeof(LogAnalyzer.Core.Services.LicenseService)) is not LogAnalyzer.Core.Services.LicenseService license) return;
            var viewModel = new AboutViewModel(license, LogAnalyzer.Dfir.Integrity.ReleaseSignature.Current?.DisplayText,
                LogAnalyzer.Core.Services.LicenseGate.ReadOnlyBanner, LogAnalyzer.Core.Services.LicenseGate.EffectiveUtcNow, System.AppContext.BaseDirectory);
            new AboutWindow(viewModel, RenewLicense) { Owner = this }.ShowDialog();
        }

        /// <summary>Read-only banner and „Despre și licență”: opens the activation window; after a successful activation asks whether to close, so that every page starts with the new rights.</summary>
        private void RenewLicense_Click(object sender, RoutedEventArgs e) => RenewLicense(this);

        private void RenewLicense(Window owner)
        {
            if (LogAnalyzer.UI.AppComposition.ServiceProvider?.GetService(typeof(ActivationWindow)) is not ActivationWindow window) return;
            window.Owner = owner;
            window.OpenedFromApplication();
            if (window.ShowDialog() != true) return;
            LogAnalyzer.UI.Services.LicenseRenewal.AfterActivation(
                (question, title) => MessageBox.Show(owner, question, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes,
                () =>
                {
                    if (!ReferenceEquals(owner, this)) owner.Close();   // „Despre și licență” is modal over this window
                    Dispatcher.BeginInvoke(new System.Action(Close));
                });
        }

        private void Operator_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            var button = (System.Windows.Controls.Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.DataContext = button.DataContext;
            button.ContextMenu.IsOpen = true;
        }

        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            LogAnalyzer.UI.Services.CollectAllState.Instance.WatchLoadedData(viewModel.Events, viewModel.LiveAlerts, viewModel.RegistryArtifacts);
            LogAnalyzer.UI.Views.Controls.PageShortcuts.Attach(this);   // F5 and Ctrl+F
            AttachPageFocus(viewModel);   // F6, and the focus follows a jump into the page
            PreviewKeyDown += (_, e) =>
            {
                if (!StartsControl(e.Key, System.Windows.Input.Keyboard.Modifiers, System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase)) return;
                e.Handled = true;   // also while a control runs: the shortcut is never the press of the button that has the focus
                if (viewModel.Home.RunStationControlCommand.CanExecute(null)) viewModel.Home.RunStationControlCommand.Execute(null);
            };
            // plan 2026-11-04: product, module and descriptor ("LogAnalyzer DFIR · Insula — Stație izolată")
            Title = LogAnalyzer.Core.Services.Edition.ModuleCatalog.ProductName + " · " + LogAnalyzer.Core.Services.Edition.ModuleCatalog.DisplayName(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current);
            // the media page is „alive” for the whole session: first inventory and live supervision start with the main window
            // start the device inventory and live supervision a few seconds after the window is up, so they do not compete with the first frame
            Loaded += async (_, _) => { await System.Threading.Tasks.Task.Delay(3000); viewModel.MediaCenter.Activate(); };
            // owner decision 2026-10-22: the guide opens once after the first sign-in (this window exists only after it); modeless, so nothing waits for it
            Loaded += (_, _) => Dispatcher.BeginInvoke(new System.Action(() => FirstRunGuideLauncher.ShowIfFirstTime()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Closed += (_, _) => viewModel.MediaCenter.Dispose();
            Closing += (_, e) => AskBeforeLosingWork(viewModel, e);

            // Lab 2026-11-10 (Insula on a VM): a sidebar item only navigated on a click. Checked from the keyboard (arrow keys inside the radio group)
            // or by a screen reader (UI Automation Select), the item showed as selected while the page stayed the old one. A checked item now opens its
            // page, and a page opened from elsewhere (a Home card, a search result) checks its own item, so the menu and the content never disagree.
            AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
            {
                if (_syncingSidebar || e.OriginalSource is not System.Windows.Controls.RadioButton { GroupName: SidebarGroup } rb) return;
                if (SidebarTab(rb) is not { } tab || tab == viewModel.SelectedTabIndex) return;
                if (!viewModel.OpenTab(tab)) SyncSidebar(viewModel.SelectedTabIndex);   // refused (licence / module): the menu goes back to the open page
            }));
            viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.SelectedTabIndex)) SyncSidebar(viewModel.SelectedTabIndex); };
            Loaded += (_, _) => SyncSidebar(viewModel.SelectedTabIndex);   // the start page chosen in „Setări” is open before the menu exists

            // Design step 7 (2026-11-10): a sidebar item's default tooltip is its own name, there for a name cut with "…". When the name is shown whole,
            // the tooltip only repeated it and covered the item below; it now opens only for a cut name. A tooltip with other text (an explanation) always opens.
            AddHandler(FrameworkElement.ToolTipOpeningEvent, new System.Windows.Controls.ToolTipEventHandler((_, e) =>
            {
                if (e.OriginalSource is System.Windows.Controls.RadioButton { GroupName: SidebarGroup } rb && RepeatsUntrimmedName(rb)) e.Handled = true;
            }));
        }

        /// <summary>
        /// Ctrl+Enter with the focus on a button: the button takes Enter for its own press, also with Ctrl, so the shortcut of the window (its KeyBinding) is never reached. After
        /// „Schimbă scopul…” it opened the same window again and the control did not start (T12-20). Everywhere else the KeyBinding does it.
        /// </summary>
        internal static bool StartsControl(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers, bool focusOnButton) =>
            key == System.Windows.Input.Key.Enter && modifiers == System.Windows.Input.ModifierKeys.Control && focusOnButton;

        private bool _closeAsked, _closeAgreed;

        /// <summary>
        /// A window closed in the middle of an import, a collection or a control asks first. The question comes after this call: when the application itself ends (sign-out, the lock window,
        /// an error, Windows shutting down) the window closes whatever is said here, and nobody is asked a question whose answer does not count.
        /// </summary>
        private void AskBeforeLosingWork(MainViewModel viewModel, System.ComponentModel.CancelEventArgs e)
        {
            if (e.Cancel || _closeAgreed) return;
            CommitPendingEdit();
            if (viewModel.LostByClosing() is not { } lost) return;
            e.Cancel = true;
            if (_closeAsked) return;
            _closeAsked = true;
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                try { _closeAgreed = CloseQuestionWindow.Ask(this, lost); }
                finally { _closeAsked = false; }
                if (_closeAgreed) Close();
            }));
        }

        /// <summary>A cell still being typed in counts as typed: it is put into its table before the question.</summary>
        private static void CommitPendingEdit()
        {
            for (var d = System.Windows.Input.Keyboard.FocusedElement as DependencyObject; d is System.Windows.Media.Visual; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is System.Windows.Controls.DataGrid grid) { grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true); return; }
        }

        /// <summary>For the ways out that end the application without asking the window (sign-out): true = leave.</summary>
        internal bool ConfirmLeaving()
        {
            CommitPendingEdit();
            return DataContext is not MainViewModel vm || vm.LostByClosing() is not { } lost || (_closeAgreed = CloseQuestionWindow.Ask(this, lost));
        }

        /// <summary>True when the item's tooltip is just its name and the name is shown whole (nothing cut with "…").</summary>
        private static bool RepeatsUntrimmedName(System.Windows.Controls.RadioButton rb)
        {
            if (rb.ToolTip is not string tip || !string.Equals(tip, rb.Content as string, System.StringComparison.Ordinal)) return false;
            var tb = FindText(rb);
            if (tb is null || tb.ActualWidth <= 0) return false;
            var formatted = new System.Windows.Media.FormattedText(tb.Text, System.Globalization.CultureInfo.CurrentUICulture, tb.FlowDirection,
                new System.Windows.Media.Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, tb.Foreground,
                System.Windows.Media.VisualTreeHelper.GetDpi(tb).PixelsPerDip);
            return formatted.WidthIncludingTrailingWhitespace <= tb.ActualWidth + 0.5;
        }

        private static System.Windows.Controls.TextBlock? FindText(DependencyObject root)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is System.Windows.Controls.TextBlock tb) return tb;
                if (FindText(c) is { } found) return found;
            }
            return null;
        }

        private const string SidebarGroup = "Sidebar";
        private bool _syncingSidebar;

        /// <summary>The tab a sidebar item opens (its CommandParameter), or null.</summary>
        internal static int? SidebarTab(System.Windows.Controls.RadioButton rb) =>
            int.TryParse(rb.CommandParameter?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;

        /// <summary>Checks the sidebar item of the open page; when the page has no visible item (it lives in the collapsed "Avansat" list), no item stays checked.</summary>
        private void SyncSidebar(int tab)
        {
            if (_syncingSidebar) return;
            _syncingSidebar = true;
            try
            {
                var items = new System.Collections.Generic.List<System.Windows.Controls.RadioButton>();
                Collect(this, items);
                var match = items.Find(r => SidebarTab(r) == tab);
                if (match is not null)
                {
                    if (match.IsChecked != true) match.IsChecked = true;
                    // T9-18: later, when „Avansat” is laid out: the open page is seen in the menu also when the jump came from Ctrl+K or from a page
                    Dispatcher.BeginInvoke(new System.Action(() => match.BringIntoView()), System.Windows.Threading.DispatcherPriority.Background);
                }
                else foreach (var r in items) if (r.IsChecked == true) r.IsChecked = false;
            }
            finally { _syncingSidebar = false; }
        }

        private static void Collect(DependencyObject root, System.Collections.Generic.List<System.Windows.Controls.RadioButton> into)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is System.Windows.Controls.RadioButton { GroupName: SidebarGroup } rb) into.Add(rb);
                else Collect(c, into);
            }
        }
    }

    /// <summary>
    /// Takes the width it is given and asks for none: in the header, which can scroll sideways, a control would otherwise be as wide as its longest text. The width comes only when it
    /// is arranged (the header is measured without one), so the child is measured again then; kept at the width of its first measure, the box was cut at the right and its hint
    /// ran under „Enter” (T12-13). The last width is remembered: the next measure asks for the same and the layout settles.
    /// </summary>
    public sealed class NoWidthOfItsOwn : System.Windows.Controls.Decorator
    {
        private double _width;

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child is null) return default;
            Child.Measure(new Size(_width, constraint.Height));
            return new Size(0, Child.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            if (Child is not null && _width != arrangeSize.Width)
            {
                _width = arrangeSize.Width;
                Child.Measure(arrangeSize);
            }
            return base.ArrangeOverride(arrangeSize);
        }
    }
}