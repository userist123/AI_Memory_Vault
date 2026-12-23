using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>
    /// A page of the main window that is built the first time it is shown, then kept (owner 2026-10-11: startup built all 23 pages even when only one
    /// is opened). The page's view comes from <see cref="Page"/>; it inherits the main window's DataContext like an inline page would.
    /// The view sits in a <see cref="ScrollViewer"/> (<see cref="Host"/>) so that on a small monitor (1366x768, 1280x720) every part of the page is
    /// reachable: the view gets the size of the viewport when that is at least <see cref="MinPageWidth"/> x <see cref="MinPageHeight"/> (so a DataGrid on a
    /// star row keeps its own scrolling and virtualization), and scrolls the whole page below that. A page that is one scroll area of its own always gets the
    /// viewport itself (<see cref="ScrollsItself"/>).
    /// </summary>
    [ContentProperty(nameof(Page))]
    public sealed class LazyPage : ContentControl
    {
        /// <summary>
        /// The smallest page size the views are laid out for; a smaller viewport scrolls instead of squeezing the page. 740 wide: a 1024 px window
        /// leaves 768 px beside the menu, less the vertical scroll bar (lab 2026-11-07: at 880 every page scrolled sideways and cut its right edge).
        /// </summary>
        public const double MinPageWidth = 740, MinPageHeight = 560;

        public DataTemplate? Page { get; set; }

        /// <summary>The scroll host that holds the page's view (null until the page is realized).</summary>
        public ScrollViewer? Host => Content as ScrollViewer;

        /// <summary>The page's view itself (null until the page is realized).</summary>
        public FrameworkElement? View => Host?.Content as FrameworkElement;

        public LazyPage()
        {
            Focusable = false;
            IsVisibleChanged += (_, e) => { if (e.NewValue is true) Realize(); };
            Loaded += (_, _) => { if (IsVisible) Realize(); };
        }

        /// <summary>True once the page's view exists (tests and the startup log use it).</summary>
        public bool IsRealized => Content is not null;

        public void Realize()
        {
            if (Content is not null || Page is null) return;
            if (!Page.IsSealed) Page.Seal();      // XAML seals templates itself; one built in code must be sealed before use
            var built = Page.LoadContent();
            if (built is not FrameworkElement view) { Content = built; return; }
            var host = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
                Content = view,
            };
            host.SizeChanged += (_, _) => Fit(host, view);
            // a page that grows past the viewport (PageFill raises its MinHeight) gets the vertical scroll bar: its width comes off the page width
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(MinHeightProperty, typeof(FrameworkElement))
                .AddValueChanged(view, (_, _) => Fit(host, view));
            Content = host;
        }

        /// <summary>The size the view is given for a viewport: the viewport itself, but never below the minimum page size (the scroll bars then appear).</summary>
        public static Size PageSize(double viewportWidth, double viewportHeight) => PageSize(viewportWidth, viewportHeight, 0);

        /// <summary>As <see cref="PageSize(double, double)"/> for a view that needs at least <paramref name="viewMinHeight"/> (it then scrolls vertically).</summary>
        /// <param name="minPageHeight">0 for a page that scrolls itself: it has no height to defend.</param>
        public static Size PageSize(double viewportWidth, double viewportHeight, double viewMinHeight, double minPageHeight = MinPageHeight)
        {
            bool vbar = viewportHeight < Math.Max(minPageHeight, viewMinHeight);
            double w = Math.Max(viewportWidth - (vbar ? SystemParameters.VerticalScrollBarWidth : 0), MinPageWidth);
            double h = Math.Max(viewportHeight - (w > viewportWidth ? SystemParameters.HorizontalScrollBarHeight : 0), minPageHeight);
            return new Size(w, h);
        }

        /// <summary>
        /// The whole page is one scroll area. Under the minimum height it sat, taller than the viewport, inside a second one: the wheel is taken by the inner area also at its
        /// end, so the last part of the page could not be reached with it (T12-8).
        /// </summary>
        internal static bool ScrollsItself(FrameworkElement view) =>
            view is UserControl { Content: ScrollViewer { VerticalScrollBarVisibility: ScrollBarVisibility.Auto or ScrollBarVisibility.Visible } };

        private static void Fit(ScrollViewer host, FrameworkElement view)
        {
            if (host.ActualWidth <= 0 || host.ActualHeight <= 0) return;
            var s = PageSize(host.ActualWidth, host.ActualHeight, view.MinHeight, ScrollsItself(view) ? 0 : MinPageHeight);
            view.Width = s.Width; view.Height = s.Height;
        }
    }
}
