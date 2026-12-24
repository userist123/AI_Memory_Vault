using System.Reflection;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Who listens to the session of the application (a static event) while a test signs people in. A window built by another test stays on that list after its
/// thread has ended, and being told of a sign-in fails in it: the test starts with an empty list, and the former one is put back at the end.
/// </summary>
internal sealed class SessionListeners : IDisposable
{
    private static readonly FieldInfo Field = typeof(AuthApp).GetField(nameof(AuthApp.SessionChanged), BindingFlags.Static | BindingFlags.NonPublic)!;
    private readonly object? _before = Field.GetValue(null);

    public SessionListeners() => Field.SetValue(null, null);
    public void Dispose() => Field.SetValue(null, _before);
}
