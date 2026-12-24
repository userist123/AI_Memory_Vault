using Xunit;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Who may change the trust the station rests on, and a profile or register that cannot be read is never an empty or an undefined one.</summary>
public sealed class ControlRulesAndRightsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-rights-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static AuthSession Session(AuthRole role) => new("s", "user", role, false, SignInMode.Password, null, null, DateTimeOffset.UtcNow);

    public static TheoryData<string> WithoutTheRight => ["operator", "nobody", "locked", "ended"];

    private static AuthSession? Who(string who) => who switch
    {
        "operator" => Session(AuthRole.Operator),
        "locked" => Locked(),
        "ended" => Ended(),
        _ => null,
    };
    private static AuthSession Locked() { var s = Session(AuthRole.Administrator); s.Locked = true; return s; }
    private static AuthSession Ended() { var s = Session(AuthRole.Administrator); s.Ended = true; return s; }

    [Theory]
    [MemberData(nameof(WithoutTheRight))]
    public void Only_an_administrator_writes_the_officer_list_and_the_signature_trust(string who)
    {
        var store = new OfficerStore(Path.Combine(_dir, "officers.json"));
        var file = Path.Combine(_dir, "ca.cer");
        using var ca = new TestCa("Test CA", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(file, ca.PublicDer);
        var trust = Path.Combine(_dir, "trust");
        using var scope = OperatorIdentity.Scope(Who(who), authenticationRequired: true);

        Assert.Throws<HostChangeNotAuthorizedException>(() => store.Save(new OfficerStoreData { Officers = [new SecurityOfficerRow { Name = "x" }] }));
        Assert.Throws<HostChangeNotAuthorizedException>(() => QualifiedSignatureTrust.Import(file, trust));
        Assert.False(File.Exists(store.Path));
        Assert.False(Directory.Exists(trust));
    }

    [Fact]
    public void The_administrator_writes_and_officers_already_registered_stay_readable()
    {
        var store = new OfficerStore(Path.Combine(_dir, "officers.json"));
        using (OperatorIdentity.Scope(Session(AuthRole.Administrator), true))
            store.Save(new OfficerStoreData { Officers = [new SecurityOfficerRow { Name = "x" }] });
        using (OperatorIdentity.Scope(Session(AuthRole.Operator), true))
        {
            Assert.Single(store.TryLoad(out var problem).Officers);
            Assert.Null(problem);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ damaged")]
    public void A_damaged_officer_list_is_said_and_is_never_written_over(string content)
    {
        var store = new OfficerStore(Path.Combine(_dir, "officers.json"));
        File.WriteAllText(store.Path, content);
        Assert.Empty(store.TryLoad(out var problem).Officers);
        Assert.NotNull(problem);
        Assert.Throws<InvalidOperationException>(() => store.Save(new OfficerStoreData()));
        Assert.Equal(content, File.ReadAllText(store.Path));
    }

    private string ProfileFile()
    {
        var path = Path.Combine(_dir, "procedure_profile.json");
        ProfileStore.Save(new ProcedureProfile { StationLevel = "secret" }, path, out _);
        return path;
    }

    [Fact]
    public void A_profile_held_open_is_unreadable_and_is_read_again_once_released()
    {
        var path = ProfileFile();
        var provider = new ProfileProvider(path);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(provider.Current);
            Assert.Contains("ținut deschis de alt program", provider.Unreadable);
        }
        var revision = provider.Revision;
        Assert.NotNull(provider.Current);
        Assert.Null(provider.Unreadable);
        Assert.True(provider.Revision > revision);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ damaged")]
    [InlineData("{\"schema_version\":\"9.0\"}")]
    public void A_damaged_profile_is_unreadable_not_undefined_and_a_missing_one_is_only_undefined(string content)
    {
        var path = Path.Combine(_dir, "procedure_profile.json");
        var provider = new ProfileProvider(path);
        Assert.Null(provider.Current);
        Assert.Null(provider.Unreadable);
        File.WriteAllText(path, content);
        provider.Reload();
        Assert.Null(provider.Current);
        Assert.NotNull(provider.Unreadable);
    }

    [Fact]
    public void A_register_held_open_is_an_error_never_an_empty_register()
    {
        var path = Path.Combine(_dir, "users.json");
        File.WriteAllText(path, "{}");
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var r = RegisterStore.Load<UsersRegister>(path);
        Assert.Null(r.Register);
        Assert.True(r.HasErrors);
    }
}
