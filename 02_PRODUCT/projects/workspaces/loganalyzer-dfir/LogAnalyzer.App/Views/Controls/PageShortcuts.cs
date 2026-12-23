using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>
    /// F5 and Ctrl+F of the main window. F5 presses the reload button of the page on screen (nothing where the page has none); Ctrl+F goes to the
    /// filter field of the page, else to the global search. Nothing is done that the page does not already offer.
    /// </summary>
    public static class PageShortcuts
    {
        public static void Attach(Window window)
        {
            // a row still being typed is not yet in its table: it is put there before any button acts (Reîncarcă, Salvează, a change of page),
            // so the page knows there is something to lose. Click is raised before the command of the button runs.
            window.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (!InTable(e.OriginalSource as DependencyObject)) CommitTypedRows(window); }), true);
            window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                // while somebody types, a reload could take the text away
                if (e.OriginalSource is TextBoxBase { IsReadOnly: false } or PasswordBox) return;
                CommitTypedRows(window);
                foreach (var element in Shown(window))
                    if (element is Button { IsEnabled: true, Content: string label, Command: { } command } button && IsReload(label) && command.CanExecute(button.CommandParameter))
                    {
                        command.Execute(button.CommandParameter);
                        e.Handled = true;
                        return;
                    }
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                TextBox? global = null;
                foreach (var element in Shown(window))
                {
                    if (element is not TextBox { IsEnabled: true, IsReadOnly: false } box) continue;
                    if (IsPageFilter(AutomationProperties.GetName(box))) { Go(box); e.Handled = true; return; }
                    if (BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path?.Path == "SearchText") global = box;
                }
                if (global is null) return;
                Go(global);
                e.Handled = true;
            }
        };
        }

        private static void CommitTypedRows(Window window)
        {
            foreach (var element in Shown(window))
                if (element is DataGrid { IsReadOnly: false } grid) grid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private static bool InTable(DependencyObject? element)
        {
            for (; element is Visual; element = VisualTreeHelper.GetParent(element))
                if (element is DataGrid) return true;
            return false;
        }

        internal static bool IsReload(string label) => label is "Reîncarcă" or "Reîmprospătează";

        /// <summary>A field that narrows the page, by the name a screen reader says.</summary>
        internal static bool IsPageFilter(string name) => name.StartsWith("Filtrează", StringComparison.Ordinal) || name.StartsWith("Caută în", StringComparison.Ordinal);

        private static void Go(TextBox box)
        {
            box.Focus();
            box.SelectAll();
        }

        private static IEnumerable<DependencyObject> Shown(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is UIElement { IsVisible: false }) continue;
                yield return child;
                foreach (var below in Shown(child)) yield return below;
            }
        }
    }
}
