using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T7-14, 23.12.2026: the reports said „Verificator: admin.demo” although the name was typed when the account was made. A document names the person; the sealed audit keeps the account.</summary>
public sealed class OperatorNamedTests
{
    private const string Ion = @"CORP\ion";
    private static AuthSession Session(string person) => new(Ion, person, AuthRole.Operator, false, SignInMode.Card, null, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_document_names_the_person_with_the_account_and_only_the_account_when_the_name_is_not_known()
    {
        var ion = Session(" Ion Popescu ");
        using (OperatorIdentity.Scope(ion, true)) Assert.Equal(@"Ion Popescu (cont: CORP\ion)", OperatorIdentity.WhoNamed);
        using (OperatorIdentity.Scope(Session(" "), true)) Assert.Equal(Ion, OperatorIdentity.WhoNamed);
        using (OperatorIdentity.Scope(null, false)) Assert.Equal(OperatorIdentity.WhoDomainQualified, OperatorIdentity.WhoNamed);
        ion.Locked = true;
        using (OperatorIdentity.Scope(ion, true)) Assert.Equal("(neautentificat)", OperatorIdentity.WhoNamed);
    }

    [Fact]
    public void The_sealed_audit_keeps_the_account()
    {
        var dir = Path.Combine(Path.GetTempPath(), "la-named-" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new AuthService(dir, false, security: AuthStoreSecurity.ForTests(StoreAclResult.Ok, new byte[32]));
            using (OperatorIdentity.Scope(Session("Ion Popescu"), true))
            {
                Assert.Equal((Ion, Ion), (OperatorIdentity.Who, OperatorIdentity.WhoDomainQualified));
                svc.AuditOperation(null, "control.run", "3 zone");
            }
            var written = Json.ReadLines<AuthAuditEntry>(svc.AuditPath).Single(e => e.Event == "control.run");
            Assert.Equal((Ion, Ion), (written.Who, written.Account));
            Assert.DoesNotContain("Popescu", File.ReadAllText(svc.AuditPath));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
