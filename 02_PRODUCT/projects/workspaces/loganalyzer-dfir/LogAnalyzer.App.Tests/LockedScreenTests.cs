using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Session lock (MVP audit 2026-12-22): only the main window was hidden, so the details of an alert, a message box or a file dialog stayed readable on a locked
/// station; and a page that refreshed itself under a still pointer counted as somebody working, so the station never locked. Real windows, real message boxes.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class LockedScreenTests
{
    [Fact]
    public void While_locked_only_the_lock_window_is_on_the_screen_and_the_others_come_back_after()
    {
        Wp18AccessibilityTests.OnSta(() =>
        {
            Window main = Open("principală"), detail = Open("detalii", main), closedMeanwhile = Open("închisă între timp"), hiddenByTheApp = Open("ascunsă de aplicație");
            Window? late = null;
            var lockWindow = new Window { Title = "blocare", Width = 200, Height = 100 };
            try
            {
                var screen = new LockedScreen(lockWindow);
                lockWindow.Show();
                PumpUntil(() => !OnScreen(main) && !OnScreen(detail) && !OnScreen(closedMeanwhile) && !OnScreen(hiddenByTheApp));
                Assert.True(OnScreen(lockWindow), "the lock window stays");
                Assert.True(main.IsVisible && detail.IsVisible, "hidden from the screen, not closed or cancelled for WPF");

                late = Open("deschisă în timpul blocării");
                PumpUntil(() => !OnScreen(late));
                closedMeanwhile.Close();
                hiddenByTheApp.Hide();
                Assert.True(OnScreen(lockWindow) && IsWindowEnabled(Handle(lockWindow)));

                lockWindow.Close();
                screen.ShowAgain();
                Assert.True(OnScreen(main) && OnScreen(detail) && OnScreen(late), "the windows are back");
                Assert.False(OnScreen(hiddenByTheApp), "a window the application hid itself stays hidden");
                Pump(300);
                Assert.True(OnScreen(main), "nothing hides them again after the unlock");
            }
            finally { foreach (var w in new[] { late, detail, hiddenByTheApp, main, lockWindow }) w?.Close(); }
            return 0;
        });
    }

    [Fact]
    public void A_message_box_opened_while_locked_is_not_seen_does_not_block_the_unlock_and_is_shown_after_it()
    {
        var caption = "LA-test-" + Guid.NewGuid().ToString("N");
        bool hiddenWhileLocked = false, lockUsable = false, seenAfter = false;
        var order = new List<string>();
        Wp18AccessibilityTests.OnSta(() =>
        {
            var main = Open("principală");
            var lockWindow = new Window { Title = "blocare", Width = 200, Height = 100 };
            var screen = new LockedScreen(lockWindow);
            lockWindow.Loaded += (_, _) => After(100, () => { MessageBox.Show("Rezultatul rulării", caption); order.Add("answered"); });
            lockWindow.Closed += (_, _) => { order.Add("unlocked"); screen.ShowAgain(); };
            When(() => FindWindow("#32770", caption) is var box && box != IntPtr.Zero && !IsWindowVisible(box) && !OnScreen(main) && IsWindowEnabled(Handle(lockWindow)), found =>
            {
                hiddenWhileLocked = found;
                lockUsable = IsWindowEnabled(Handle(lockWindow));
                lockWindow.DialogResult = true;
                When(() => IsWindowVisible(FindWindow("#32770", caption)) && OnScreen(main), shown => { seenAfter = shown; LockedScreen.DismissDialogs(); });
            });
            try { Assert.True(lockWindow.ShowDialog()); }
            finally { main.Close(); }
            return 0;
        });
        Assert.True(hiddenWhileLocked, "its text stayed on the screen of a locked station");
        Assert.True(lockUsable, "the message box had disabled the lock window: nobody could have unlocked the station");
        Assert.True(seenAfter, "the message and the main window are shown after the unlock, before the message is answered");
        Assert.Equal(["unlocked", "answered"], order);
    }

    [Theory]
    [InlineData(MessageBoxButton.YesNo, MessageBoxResult.No)]
    [InlineData(MessageBoxButton.YesNoCancel, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButton.OKCancel, MessageBoxResult.Cancel)]
    public void Leaving_a_locked_session_answers_an_open_question_with_no(MessageBoxButton buttons, MessageBoxResult expected)
    {
        var answer = Wp18AccessibilityTests.OnSta(() =>
        {
            After(500, LockedScreen.DismissDialogs);
            return MessageBox.Show("Continuați?", "LA-test-" + Guid.NewGuid().ToString("N"), buttons);
        });
        Assert.Equal(expected, answer);
    }

    [Fact]
    public void A_still_pointer_and_a_repeating_key_are_nobody_and_a_moved_pointer_a_key_or_a_click_is_somebody()
    {
        Wp18AccessibilityTests.OnSta(() =>
        {
            (int X, int Y)? pointer = (10, 10);
            var activity = new SessionActivity(() => pointer);
            var move = new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent };
            activity.IsSomebody(move);                                                      // where the pointer is at the beginning
            Assert.False(activity.IsSomebody(move), "WPF repeats the move when the content under the pointer changes");
            pointer = null;
            Assert.False(activity.IsSomebody(move), "no pointer can be read while Windows shows its own locked desktop");
            pointer = (11, 10);
            Assert.True(activity.IsSomebody(move));

            using var source = new HwndSource(new HwndSourceParameters("sursă"));
            var focus = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, null) { RoutedEvent = Keyboard.GotKeyboardFocusEvent };
            Assert.False(activity.IsSomebody(focus), "the program moved the focus");
            Assert.True(activity.IsSomebody(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.A) { RoutedEvent = Keyboard.KeyDownEvent }));
            Assert.True(activity.IsSomebody(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent }));
            Assert.True(activity.IsSomebody(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent }));
            return 0;
        });
    }

    private static Window Open(string title, Window? owner = null)
    {
        var w = new Window { Title = title, Width = 240, Height = 120, ShowActivated = false };
        if (owner is not null) w.Owner = owner;
        w.Show();
        return w;
    }

    private static IntPtr Handle(Window w) => new WindowInteropHelper(w).Handle;
    private static bool OnScreen(Window w) => IsWindowVisible(Handle(w));

    private static void After(int milliseconds, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    /// <summary>Runs <paramref name="then"/> as soon as <paramref name="condition"/> holds (true), or after ten seconds without it (false).</summary>
    private static void When(Func<bool> condition, Action<bool> then)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            bool now = condition();
            if (!now && clock.Elapsed < TimeSpan.FromSeconds(10)) return;
            timer.Stop();
            then(now);
        };
        timer.Start();
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        After(milliseconds, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++) Pump(50);
        Assert.True(condition(), "a window of the application is still on the screen of a locked station");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
}
