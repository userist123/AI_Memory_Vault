using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// Locks the application on inactivity (all sessions) and, for a card session only, when the card leaves the keyboard slot. A password session
    /// (primary administrator) locks on inactivity only. A disabled account or card ends the session at once.
    /// </summary>
    public sealed class SessionGuard
    {
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly SessionActivity _activity = new();

        public void Start()
        {
            InputManager.Current.PreProcessInput += OnInput;
            _timer.Tick += async (_, _) => await TickAsync();
            _timer.Start();
        }

        private void OnInput(object sender, PreProcessInputEventArgs e)
        {
            if (AuthApp.Session is { } s && _activity.IsSomebody(e.StagingItem.Input)) s.Touch(DateTimeOffset.UtcNow);
        }

        private async Task TickAsync()
        {
            if (AuthApp.Session is not { } s) return;
            _timer.Stop();                               // one check at a time; the next one is set after this one, or after the lock
            var status = await Task.Run(() => Check(s));
            if (status == SessionStatus.Active) _timer.Start();
            else Lock(s, status);
        }

        private static SessionStatus Check(AuthSession s)
        {
            try { return AuthApp.Service.CheckSession(s, AuthApp.Cards); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The audit entry of a lock could not be written: the lock stands all the same.
                return s.Ended ? SessionStatus.Ended : s.Locked ? SessionStatus.Locked : SessionStatus.Active;
            }
        }

        private void Lock(AuthSession s, SessionStatus status)
        {
            var window = new Views.SignInWindow(status == SessionStatus.Ended ? Views.SignInWindowMode.Ended : Views.SignInWindowMode.Unlock, s);
            var screen = new LockedScreen(window);
            // Done when the lock window closes and not when ShowDialog returns: a message box that background work opened meanwhile runs its own loop on top of
            // ShowDialog, which returns only after somebody has answered it.
            window.Closed += (_, _) =>
            {
                if (window.DialogResult == true && !s.Locked && !s.Ended) { screen.ShowAgain(); _timer.Start(); return; }
                try { AuthApp.Service.SignOut(s); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the application closes even when the audit cannot be written
                screen.EndApplication();
            };
            window.ShowDialog();
        }
    }

    /// <summary>
    /// What counts as somebody at the station: a key, a button of the mouse, the wheel, or a pointer that really moved. WPF also raises a mouse move when the
    /// content under a still pointer changes, and focus events when the program moves the focus, so a page that refreshes itself kept an abandoned session open.
    /// A key that repeats counts once: something lying on the keyboard is nobody.
    /// </summary>
    internal sealed class SessionActivity(Func<(int X, int Y)?>? pointer = null)
    {
        private readonly Func<(int X, int Y)?> _pointer = pointer ?? ReadPointer;
        private (int X, int Y)? _last;

        public bool IsSomebody(InputEventArgs input) => input switch
        {
            KeyEventArgs key => !key.IsRepeat,
            MouseButtonEventArgs or MouseWheelEventArgs => true,
            MouseEventArgs => Moved(),
            _ => false,
        };

        private bool Moved()
        {
            if (_pointer() is not { } now || now == _last) return false;
            _last = now;
            return true;
        }

        private static (int X, int Y)? ReadPointer() => GetCursorPos(out var p) ? (p.X, p.Y) : null;

        private struct Point { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    }
}
