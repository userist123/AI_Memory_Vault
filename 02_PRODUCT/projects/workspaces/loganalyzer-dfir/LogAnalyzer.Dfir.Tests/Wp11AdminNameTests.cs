using LogAnalyzer.Dfir.Model;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

public class Wp11AdminNameTests
{
    private static List<Finding> For(string name, string domain) => Run([
        Sec(4720, 0, ("TargetUserName", name), ("TargetDomainName", domain), ("TargetSid", "S-1-5-21-1-2-3-1105"), ("SubjectUserName", "ion"), ("SubjectDomainName", domain)),
        Sec(4732, 1, ("MemberName", "-"), ("MemberSid", "S-1-5-21-1-2-3-1105"), ("TargetUserName", "Administrators"), ("TargetSid", "S-1-5-32-544"), ("SubjectUserName", "ion"), ("SubjectDomainName", domain)),
    ]);

    [Fact]
    public void A_local_admin_underscore_account_may_be_Windows_own_and_keeps_its_severity()
    {
        var host = Sec(4720, 0).Host.Split('.')[0];
        var marked = For("admin_ion", host);
        var plain = For("adminion", host);
        foreach (var rule in new[] { "ACCOUNT-CREATED", "ACCOUNT-ADDED-PRIVILEGED-GROUP" })
        {
            var f = One(marked, rule);
            Assert.Contains("protecția administratorului", f.PlainWhat);
            Assert.Contains("protecția administratorului", f.Description);
            Assert.Equal(One(plain, rule).Severity, f.Severity);
            Assert.DoesNotContain("protecția administratorului", One(plain, rule).PlainWhat);
        }
    }

    [Fact]
    public void A_domain_account_of_that_name_is_not_told_as_Windows_own() =>
        Assert.DoesNotContain("protecția administratorului", One(For("admin_ion", "ALTDOMENIU"), "ACCOUNT-CREATED").PlainWhat);
}
