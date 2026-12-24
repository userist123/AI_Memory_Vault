using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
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
        private LockedScreen? _screen;

        /// <summary>The guard of this application; null before sign-in (and in tests).</summary>
        private static SessionGuard? _current;
        private bool _lockShown;

        /// <summary>„Blochează acum” (header and Ctrl+Shift+L).</summary>
        public static System.Windows.Input.ICommand LockCommand { get; } = new LockNowCommand();

        private sealed class LockNowCommand : System.Windows.Input.ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter) => true;
            public async void Execute(object? parameter) { if (_current is { } guard) await guard.LockNowAsync(); }
        }

        private async Task LockNowAsync()
        {
            if (_lockShown || AuthApp.Session is not { Locked: false, Ended: false } s) return;
            _timer.Stop();
            await Guarded(() =>
            {
                // the audit entry could not be written: the lock stands all the same (as in Check)
                try { AuthApp.Service.LockNow(s); }
                catch (Exception) when (s.Locked) { }
                Lock(s, SessionStatus.Locked);
                return Task.CompletedTask;
            }, ex => EndOnFailure(s, ex));
        }

        public void Start()
        {
            _current = this;
            // After the notification and not before the processing: only then has WPF said whether a key is repeating (KeyEventArgs.IsRepeat).
            // Input that a control handles is notified too.
            InputManager.Current.PostNotifyInput += OnInput;
            _timer.Tick += async (_, _) => await TickAsync();
            _timer.Start();
        }

        private void OnInput(object sender, NotifyInputEventArgs e)
        {
            if (AuthApp.Session is { } s && _activity.IsSomebody(e.StagingItem.Input)) s.Touch();
        }

        private async Task TickAsync()
        {
            if (AuthApp.Session is not { } s) return;
            _timer.Stop();                               // one check at a time; the next one is set after this one, or after the lock
            await Guarded(async () =>
            {
                var status = await Task.Run(() => Check(s));
                if (_lockShown) return;                  // „Blochează acum” while this check ran: its window is open and restarts the timer itself
                if (status == SessionStatus.Active) { TellPages(); _timer.Start(); }
                else Lock(s, status);
            }, ex => EndOnFailure(s, ex));
        }

        /// <summary>A role taken away, or a list of accounts edited outside, is seen on the open pages at once. A page that cannot be drawn again is not a reason to end the session.</summary>
        private static void TellPages()
        {
            try { AuthApp.NotifyIfChanged(); }
            catch (Exception ex) { StartupLog.Append(StartupLog.PathIn(StartupLog.DefaultDirectory, "startup_crash.log"), $"Session guard failed: telling the pages: {ex}\n"); }
        }

        /// <summary>The guard fails closed: whatever goes wrong in a step of it goes to <paramref name="failed"/>, which ends the application.</summary>
        internal static async Task Guarded(Func<Task> step, Action<Exception> failed)
        {
            try { await step(); }
            catch (Exception ex) { failed(ex); }
        }

        private static SessionStatus Check(AuthSession s)
        {
            try { return AuthApp.Service.CheckSession(s, AuthApp.Cards); }
            // The audit entry of a lock or of an end could not be written: it stands all the same. Anything else is a check that did not happen.
            catch (Exception) when (s.Ended || s.Locked) { return s.Ended ? SessionStatus.Ended : SessionStatus.Locked; }
        }

        private void Lock(AuthSession s, SessionStatus status)
        {
            _lockShown = true;
            var window = new Views.SignInWindow(status == SessionStatus.Ended ? Views.SignInWindowMode.Ended : Views.SignInWindowMode.Unlock, s);
            var screen = _screen = new LockedScreen(window);
            // Done when the lock window closes and not when ShowDialog returns: a message box that background work opened meanwhile runs its own loop on top of
            // ShowDialog, which returns only after somebody has answered it.
            window.Closed += async (_, _) => await Guarded(() =>
            {
                if (window.DialogResult == true && !s.Locked && !s.Ended) { _lockShown = false; screen.ShowAgain(); _timer.Start(); return Task.CompletedTask; }
                try { AuthApp.Service.SignOut(s); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }   // the application closes even when the audit cannot be written
                screen.EndApplication();
                return Task.CompletedTask;
            }, ex => EndOnFailure(s, ex));
            window.ShowDialog();
        }

        private const string FailureMessage =
            "Supravegherea sesiunii a eșuat, deci aplicația nu mai poate garanta blocarea ecranului. Sesiunea se încheie și aplicația se închide. " +
            "Ce era deja scris rămâne pe disc; porniți din nou aplicația și autentificați-vă.";

        /// <summary>Each step on its own: what cannot be done any more must not keep the application from closing.</summary>
        private void EndOnFailure(AuthSession s, Exception failure)
        {
            _timer.Stop();
            static void Try(Action step)
            {
                try { step(); }
                catch (Exception ex) { StartupLog.Append(StartupLog.PathIn(StartupLog.DefaultDirectory, "startup_crash.log"), $"Session guard, while closing: {ex}\n"); }
            }
            try
            {
                Try(() => StartupLog.Append(StartupLog.PathIn(StartupLog.DefaultDirectory, "startup_crash.log"), $"Session guard failed: {failure}\n"));
                Try(() => _screen?.Release());                     // or the message below would be hidden like any other window
                Try(() => AuthApp.Service.SignOut(s));
                Try(LockedScreen.DismissDialogs);
                foreach (var w in Application.Current.Windows.Cast<Window>().ToList()) Try(w.Hide);
                Try(() => MessageBox.Show(FailureMessage, "LogAnalyzer – sesiune", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally { LockedScreen.EndNow(); }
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

    /// <summary>What the lock window says (a plain class, so that it can be tested without a window).</summary>
    internal static class SessionTexts
    {
        /// <summary>Why the session is locked (<see cref="AuthSession.LockReason"/>): only the reason that happened, never a guess.</summary>
        internal static string LockedText(string? reason) => reason switch
        {
            "idle" => "Sesiunea s-a blocat după inactivitate.",
            AuthService.ManualLockReason => "Ați blocat sesiunea.",
            AuthService.AuditUnreadableReason => "Jurnalul de audit nu a putut fi citit de mai multe ori la rând, așa că sesiunea s-a blocat. Deblocarea reușește după ce fișierul poate fi citit din nou.",
            "card_removed" => "Cardul nu mai este găsit în cititor (a fost scos sau nu poate fi citit). Reintroduceți cardul și apăsați „Autentificare cu card”.",
            AuthService.AccountsUnreadableReason =>
                "Lista conturilor nu a putut fi citită de mai multe ori la rând, așa că sesiunea s-a blocat. Deblocarea reușește după ce fișierul poate fi citit din nou.",
            _ => "Sesiunea este blocată.",
        };

        /// <summary>Whose session is locked and since when: with several officers on a station the password alone does not say it (T9-17).</summary>
        internal static string LockedHeading(string account, string person, DateTimeOffset at) =>
            $"Sesiunea lui {account}" + (string.IsNullOrWhiteSpace(person) ? "" : $" ({person})") + $", blocată la {LogAnalyzer.Dfir.Language.StationClock.Romanian(at, "HH:mm")}.";

        /// <summary>Why the session was ended; "account_disabled" is also the reason for an account that is no longer in the list.</summary>
        internal static string EndedText(string? reason) => reason switch
        {
            "account_disabled" => "Contul a fost dezactivat sau nu mai este în lista conturilor.",
            "card_disabled" => "Cardul acestei sesiuni a fost dezactivat sau nu mai este înrolat pentru cont.",
            _ => "Sesiunea s-a încheiat.",
        } + " Ce era deja scris rămâne pe disc.";
    }
}
