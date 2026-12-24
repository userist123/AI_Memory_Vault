using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Windows.Containment;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A trusted program is no longer proposed for isolation: marking one needs the right of the actions on the host, and it is audited.</summary>
public sealed class TrustedProgramRightsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-trust-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static AuthSession Session(AuthRole role) => new("LAB-PC\\user", "user", role, false, SignInMode.Password, null, null, DateTimeOffset.UtcNow);

    [Fact]
    public void Only_an_administrator_adds_or_removes_a_trusted_program_and_both_are_audited()
    {
        var file = Path.Combine(_root, "trusted.json");
        var program = Path.Combine(_root, "tool.exe");
        File.WriteAllText(program, "x");
        var audit = new List<string>();
        void Note(string action, string detail) => audit.Add(action);
        using (OperatorIdentity.Scope(Session(AuthRole.Operator), authenticationRequired: true))
            Assert.Throws<HostChangeNotAuthorizedException>(() => new TrustedProgramStore(file).Trust(program, "n", "o", Note));
        Assert.False(File.Exists(file));
        Assert.Empty(audit);
        TrustedProgram added;
        using (OperatorIdentity.Scope(Session(AuthRole.Administrator), authenticationRequired: true))
            added = new TrustedProgramStore(file).Trust(program, "n", "a", Note);
        using (OperatorIdentity.Scope(Session(AuthRole.Operator), authenticationRequired: true))
        {
            var store = new TrustedProgramStore(file);
            Assert.Throws<HostChangeNotAuthorizedException>(() => store.Remove(added.Sha256, Note));
            Assert.True(store.IsTrusted(program));
        }
        using (OperatorIdentity.Scope(Session(AuthRole.Administrator), authenticationRequired: true))
            Assert.True(new TrustedProgramStore(file).Remove(added.Sha256, Note));
        Assert.False(new TrustedProgramStore(file).IsTrusted(program));
        Assert.Equal(["trusted.add", "trusted.remove"], audit);
    }
}
