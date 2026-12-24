namespace LogAnalyzer.Dfir.Auth;

public sealed partial class AuthService
{
    /// <summary>The reason of a lock the signed-in person asked for („Blochează acum”, T9-38).</summary>
    public const string ManualLockReason = "manual";

    /// <summary>
    /// Locks an open session at once: the same lock, the same audit entry (with its own reason) and the same unlock as after inactivity. A session already locked or ended
    /// is left as it is, so the reason on record stays the first one.
    /// </summary>
    public void LockNow(AuthSession session)
    {
        lock (_gate)
        {
            if (session.Ended || session.Locked) return;
            LockSession(session, ManualLockReason);
        }
    }
}
