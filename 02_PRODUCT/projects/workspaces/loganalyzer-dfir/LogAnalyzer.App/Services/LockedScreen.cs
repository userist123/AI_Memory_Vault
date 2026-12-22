using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// What is on the screen while the session is locked: the lock window and no other window of the application. Hiding only the main window left the rest in
    /// view: the details of an alert, a message with the result of a run, a save dialog over the folders of the case. Every window is hidden, also one that
    /// background work opens while the session is locked, and comes back when the session is unlocked.
    /// <para>The windows are hidden with ShowWindow and not with <see cref="Window.Hide"/>, which ends a dialog as if the person had cancelled it.</para>
    /// <para>Only the windows of the interface thread are touched: the PIN prompt of a card is opened from another thread and has to be seen.</para>
    /// </summary>
    internal sealed class LockedScreen
    {
        private const int SW_HIDE = 0, SW_SHOWNA = 8, GW_OWNER = 4, GWLP_HWNDPARENT = -8, WM_CLOSE = 0x0010, IDCANCEL = 2, IDNO = 7, MessageTextId = 0xFFFF;
        private const string NativeDialogClass = "#32770";

        private readonly Window _lock;
        private readonly DispatcherTimer _watch;
        private readonly List<IntPtr> _hidden = [];      // from the bottom of the stack to its top

        /// <summary>To be created before <paramref name="lockWindow"/> is shown; from then on nothing else of the application stays on the screen.</summary>
        public LockedScreen(Window lockWindow)
        {
            _lock = lockWindow;
            // The lock window opens first and the others are hidden right after it: an application left without a visible window loses the foreground, and
            // Windows would then open the lock window behind the other programs.
            _lock.Loaded += (_, _) => HideTheOthers();
            _lock.Closing += (_, _) => HideTheOthers();  // takes over a message that opened in the last moment: a dialog owned by the lock window dies with it
            _watch = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(100) };
            _watch.Tick += (_, _) => HideTheOthers();
            _watch.Start();
        }

        /// <summary>Hides every visible window of the thread except the lock window and its own lists and tips.</summary>
        internal void HideTheOthers()
        {
            var front = new WindowInteropHelper(_lock).Handle;
            if (front == IntPtr.Zero) return;
            bool any = false;
            foreach (var h in ThreadWindows().Where(IsWindowVisible))
            {
                if (h == front || (!IsDialogOrWindow(h) && GetWindow(h, GW_OWNER) == front)) continue;
                ShowWindow(h, SW_HIDE);
                any = true;
                if (!IsDialogOrWindow(h)) continue;      // an open list, a menu or a tip of a hidden window does not come back
                _hidden.Remove(h);
                _hidden.Add(h);
                if (GetWindow(h, GW_OWNER) == front) SetWindowLongPtr(h, GWLP_HWNDPARENT, MainWindow());
            }
            if (!any || IsWindowEnabled(front)) return;
            EnableWindow(front, true);                   // a dialog that opened meanwhile disabled the windows it found, the lock window among them
            SetActiveWindow(front);
        }

        /// <summary>The session is unlocked: the windows come back in the order they were, except those that were closed or hidden by the application meanwhile.</summary>
        public void ShowAgain()
        {
            _watch.Stop();
            var back = _hidden.Where(h => IsWindow(h) && (HwndSource.FromHwnd(h)?.RootVisual is not Window w || w.IsVisible)).ToList();
            _hidden.Clear();
            foreach (var h in back) ShowWindow(h, SW_SHOWNA);
            var top = back.LastOrDefault(IsWindowEnabled);
            if (top != IntPtr.Zero) SetForegroundWindow(top);
        }

        /// <summary>
        /// The person leaves without unlocking: the application ends although a question or a file dialog may still wait behind the lock window. One that does not
        /// react cannot keep running an application without windows, with the case it holds open.
        /// </summary>
        public void EndApplication()
        {
            _watch.Stop();
            DismissDialogs();
            Application.Current?.Shutdown();
            new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(10)); Environment.Exit(0); }) { IsBackground = true, Name = "LogAnalyzer end" }.Start();
        }

        /// <summary>Answers the message boxes of the thread with „Anulare”, or „Nu” where there is no cancel, and cancels its file dialogs.</summary>
        internal static void DismissDialogs()
        {
            foreach (var h in ThreadWindows().Where(h => ClassName(h) == NativeDialogClass))
                if (GetDlgItem(h, MessageTextId) != IntPtr.Zero) EndDialog(h, GetDlgItem(h, IDCANCEL) != IntPtr.Zero ? IDCANCEL : IDNO);
                else PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        private static bool IsDialogOrWindow(IntPtr h) =>
            HwndSource.FromHwnd(h) is { } source ? source.RootVisual is Window : ClassName(h) == NativeDialogClass;

        private static IntPtr MainWindow() => Application.Current?.MainWindow is { } main ? new WindowInteropHelper(main).Handle : IntPtr.Zero;

        /// <summary>The top-level windows of the calling thread, from the bottom of the stack to its top.</summary>
        private static List<IntPtr> ThreadWindows()
        {
            var all = new List<IntPtr>();
            EnumThreadWindows(GetCurrentThreadId(), (h, _) => { all.Add(h); return true; }, IntPtr.Zero);
            all.Reverse();
            return all;
        }

        private static string ClassName(IntPtr h)
        {
            var name = new StringBuilder(64);
            return GetClassName(h, name, name.Capacity) > 0 ? name.ToString() : "";
        }

        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint dwThreadId, EnumProc lpfn, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);
        [DllImport("user32.dll")] private static extern bool EndDialog(IntPtr hDlg, IntPtr nResult);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    }
}
