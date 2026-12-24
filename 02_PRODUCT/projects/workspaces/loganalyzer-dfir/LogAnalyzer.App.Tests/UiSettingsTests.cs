using System.IO;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The display choices of „Setări”: bounds, a file changed by hand or damaged, a start page this station does not have, and who may change the security options.</summary>
[Collection("LicenseGate")]   // the rights below read the licence gate of the process
public sealed class UiSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-uiset-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "display.settings");
    public UiSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Nothing_chosen_yet_is_the_usual_look_and_writes_nothing()
    {
        var store = new UiSettingsStore(FilePath);
        Assert.Equal(new UiSettings(), store.Current);
        Assert.Equal(1.0, store.Current.ScaleFactor);
        Assert.Equal(StartPage.Home, store.Current.StartPage);
        Assert.Equal("", store.Problem);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void A_choice_is_kept_and_a_second_window_of_the_same_user_loses_nothing()
    {
        var first = new UiSettingsStore(FilePath);
        var second = new UiSettingsStore(FilePath);
        Assert.True(first.Update(s => s with { TextScale = 115 }));
        Assert.True(second.Update(s => s with { StartPage = StartPage.Investigation }));
        var read = new UiSettingsStore(FilePath);
        Assert.Equal(115, read.Current.TextScale);
        Assert.Equal(1.15, read.Current.ScaleFactor);
        Assert.Equal(StartPage.Investigation, read.Current.StartPage);
        Assert.Equal("", read.Problem);
        Assert.Single(Directory.GetFiles(_dir));   // no temporary file stays behind
    }

    /// <summary>What a person could write by hand: none of it is applied, the usual look is used and the page can say it.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"textScale\":900,\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":0,\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":-115,\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":114,\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":\"115\",\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":115.5,\"startPage\":\"Home\"}")]
    [InlineData("{\"textScale\":115,\"startPage\":\"Politici\"}")]
    [InlineData("{\"textScale\":115,\"startPage\":\"7\"}")]
    [InlineData("{\"textScale\":115,\"startPage\":\"LastUsed\",\"lastTab\":999}")]
    [InlineData("{\"textScale\":115,\"startPage\":\"LastUsed\",\"lastTab\":-1}")]
    [InlineData("{\"textScale\":115,\"startPage\":\"LastUsed\",\"lastTab\":\"14\"}")]
    public void A_file_changed_by_hand_gives_the_usual_look_and_is_never_written_over_silently(string content)
    {
        File.WriteAllText(FilePath, content);
        var store = new UiSettingsStore(FilePath);
        Assert.Equal(new UiSettings(), store.Current);
        Assert.True(store.IsDamaged);

        Assert.False(store.Update(s => s with { TextScale = 130 }));      // applied now, not written
        Assert.Equal(1.3, store.Current.ScaleFactor);
        Assert.True(store.IsDamaged);
        Assert.Equal(content, File.ReadAllText(FilePath));

        var said = store.ReplaceDamaged();                                 // the person's own decision
        Assert.Contains("înlocuit", said);
        Assert.False(store.IsDamaged);
        var kept = Assert.Single(Directory.GetFiles(_dir, "display.settings.deteriorat-*"));
        Assert.Equal(content, File.ReadAllText(kept));
        Assert.Contains(kept, said);
        Assert.Equal(130, new UiSettingsStore(FilePath).Current.TextScale);
    }

    [Fact]
    public void A_file_that_is_held_open_is_said_and_not_replaced()
    {
        Assert.True(new UiSettingsStore(FilePath).Update(s => s with { TextScale = 115 }));
        UiSettingsStore store;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new UiSettingsStore(FilePath);
            Assert.Equal(1.0, store.Current.ScaleFactor);
            Assert.NotEqual("", store.Problem);
            Assert.False(store.IsDamaged);
            Assert.StartsWith("Nu s-a înlocuit nimic", store.ReplaceDamaged());
        }
        // free again: a change starts from what the file holds, not from the usual values shown meanwhile
        Assert.True(store.Update(s => s with { StartPage = StartPage.LastUsed, LastTab = RoleProfiles.TabTimeline }));
        Assert.Equal(new UiSettings { TextScale = 115, StartPage = StartPage.LastUsed, LastTab = RoleProfiles.TabTimeline }, new UiSettingsStore(FilePath).Current);
    }

    [Theory]
    [InlineData(100, 1.0)]
    [InlineData(115, 1.15)]
    [InlineData(130, 1.3)]
    [InlineData(99, 1.0)]
    [InlineData(131, 1.0)]
    [InlineData(int.MaxValue, 1.0)]
    [InlineData(-1, 1.0)]
    public void The_text_is_only_ever_scaled_by_a_size_that_was_checked(int size, double factor) =>
        Assert.Equal(factor, new UiSettings { TextScale = size }.ScaleFactor);

    [Fact]
    public void The_name_of_the_file_cannot_be_the_one_of_an_account()
    {
        Assert.NotEqual(".json", Path.GetExtension(UiSettingsStore.DefaultPath));
        Assert.Equal(LogAnalyzer.Dfir.Language.LanguagePreferences.DefaultDirectory(), Path.GetDirectoryName(UiSettingsStore.DefaultPath));
    }

    private static Func<int, bool> Station(StationPosture p, params string[] without) =>
        tab => ModuleCatalog.CanOpenTab(tab, p, LicenseFeatures.DefaultFor(p).Except(without).Contains, p == StationPosture.Standalone ? AppMode.AirGapped : AppMode.Network);

    [Fact]
    public void A_start_page_this_edition_or_licence_does_not_have_is_Acasa_and_is_said()
    {
        var island = Station(StationPosture.Standalone);
        // a page of the network editions, kept as the last one used (the profile was copied, or the edition changed)
        var live = new UiSettings { StartPage = StartPage.LastUsed, LastTab = 11 };
        Assert.Equal(RoleProfiles.TabHome, StartPages.Resolve(live, island));
        Assert.Contains("Monitorizare în timp real", StartPages.Note(live, island));
        Assert.Equal(11, StartPages.Resolve(live, Station(StationPosture.Internet)));
        Assert.Equal("", StartPages.Note(live, Station(StationPosture.Internet)));

        var control = new UiSettings { StartPage = StartPage.StationControl };
        Assert.Equal(RoleProfiles.TabStationControl, StartPages.Resolve(control, island));
        Assert.True(StartPages.IsOffered(StartPage.StationControl, island));
        var unlicensed = Station(StationPosture.Standalone, LicenseFeatures.ControlStation);
        Assert.Equal(RoleProfiles.TabHome, StartPages.Resolve(control, unlicensed));
        Assert.False(StartPages.IsOffered(StartPage.StationControl, unlicensed));
        Assert.Contains("Control stație", StartPages.Note(control, unlicensed));
        Assert.True(StartPages.IsOffered(StartPage.Investigation, unlicensed));
    }

    [Fact]
    public void Acasa_and_a_station_that_opened_nothing_yet_start_on_Acasa_without_a_note()
    {
        foreach (var s in new[] { new UiSettings(), new UiSettings { StartPage = StartPage.LastUsed } })
        {
            Assert.Equal(RoleProfiles.TabHome, StartPages.Resolve(s, _ => false));
            Assert.Equal("", StartPages.Note(s, _ => false));
        }
        Assert.True(StartPages.IsOffered(StartPage.Home, _ => false));
        Assert.True(StartPages.IsOffered(StartPage.LastUsed, _ => false));
    }

    private static AuthSession Person(AuthRole role) => new("persoana", "Persoana", role, false, SignInMode.Card, new string('a', 64), "cititor", DateTimeOffset.UtcNow);

    [Fact]
    public void Security_options_are_read_only_for_an_operator_and_for_nobody_and_open_for_the_administrator()
    {
        using (OperatorIdentity.Scope(Person(AuthRole.Operator), authenticationRequired: true))
            Assert.Equal(SettingsRights.AdministratorOnly, SettingsRights.SecurityRefusal());
        using (OperatorIdentity.Scope(null, authenticationRequired: true))
            Assert.Equal(SettingsRights.AdministratorOnly, SettingsRights.SecurityRefusal());
        using (OperatorIdentity.Scope(Person(AuthRole.Administrator), authenticationRequired: true))
            Assert.Null(SettingsRights.SecurityRefusal());
    }

    [Fact]
    public void With_an_expired_licence_the_administrator_reads_them_too_and_sees_why()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        const string hw = "0123456789ABCDEF";
        var file = Path.Combine(_dir, "license.lic");
        File.WriteAllText(file, LicenseService.SignV2(key, hw, new DateTime(2020, 1, 1), LicenseFeatures.ModuleId(StationPosture.Internet), "Unitatea X", LicenseFeatures.DefaultFor(StationPosture.Internet), "LIC-SET"));
        var svc = new LicenseService([Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())], file, () => hw, StationPosture.Internet);
        svc.CheckSaved();
        LicenseGate.Configure(svc);
        try
        {
            using (OperatorIdentity.Scope(Person(AuthRole.Administrator), authenticationRequired: true))
                Assert.StartsWith("Licență expirată", SettingsRights.SecurityRefusal());
        }
        finally { LicenseGate.Configure(null); }
    }
}
