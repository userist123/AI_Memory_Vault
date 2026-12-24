using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;
using static LogAnalyzer.Dfir.Tests.W14;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T5, point 3: the report said that no profile mounted the volume, while the case held the profile that did.</summary>
public class MediaMountOwnerTests
{
    private const string Serial = "STICK1";
    private const string Braced = "{11111111-2222-3333-4444-555555555555}";
    // how the two parsers really write the same volume: MountedDevices with the word „Volume”, the profile's MountPoints2 without it
    private const string FromMountedDevices = "VOLUME" + Braced;
    private static readonly DateTimeOffset At = new(2026, 11, 11, 8, 20, 0, TimeSpan.Zero);
    private static readonly MediumConnection Arrival = new(At, At.AddMinutes(37));
    private static readonly Dictionary<string, string> Volumes = new(StringComparer.OrdinalIgnoreCase) { [FromMountedDevices] = Serial };

    private static ConnectionUsage Judge(IReadOnlyList<VolumeMount> mounts, params LogonSession[] sessions) =>
        Assert.Single(MediaUsageRules.Attribute(Serial, [Arrival], Volumes, mounts, sessions));

    private static LogonSession AtTheStation(string account) => new(account, "2", At.AddHours(-1), At.AddHours(3));

    [Fact]
    public void The_two_registries_name_one_volume_in_two_forms_and_the_profile_is_found()
    {
        var r = Judge([new("ana", Braced, At)], AtTheStation("ana"));
        Assert.Equal((UsageStatus.Direct, "ana"), (r.Status, Assert.Single(r.Accounts)));
        Assert.Contains($"Ultima folosire a volumului în acest profil: {CaseClock.At(At)}.", r.Reason);
    }

    [Fact]
    public void A_mount_by_a_profile_without_a_known_owner_is_said_beside_the_session_that_is_only_a_presumption()
    {
        var r = Judge([new(MediaUsageRules.UnknownProfile, Braced, At, "EV-000016")], AtTheStation("ana"));
        Assert.Equal((UsageStatus.Inferred, "ana"), (r.Status, Assert.Single(r.Accounts)));
        Assert.StartsWith($"Un profil al cărui titular nu este cunoscut (EV-000016) a montat volumul la {CaseClock.At(At)}; stabiliți al cui este.", r.Reason);
        Assert.Contains("Doar contul „ana” avea o sesiune interactivă deschisă", r.Reason);
        Assert.Contains("presupunere", r.Reason);
        Assert.DoesNotContain("niciun profil", r.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData(MediaUsageRules.UnknownProfile)]
    public void Without_a_session_the_mount_still_counts_and_nobody_is_named(string account)
    {
        var r = Judge([new(account, Braced, At)]);
        Assert.Equal(UsageStatus.UnknownOwner, r.Status);
        Assert.Empty(r.Accounts);
        Assert.StartsWith("Un profil al cărui titular nu este cunoscut a montat volumul la ", r.Reason);
        Assert.DoesNotContain("Nu există date", r.Reason);
    }

    [Fact]
    public void A_profile_without_an_owner_beside_a_known_one_is_not_hidden()
    {
        var r = Judge([new("ana", Braced, At), new(MediaUsageRules.UnknownProfile, Braced, At.AddMinutes(5), "EV-000017")]);
        Assert.Equal((UsageStatus.Direct, "ana"), (r.Status, Assert.Single(r.Accounts)));
        Assert.DoesNotContain("numai", r.Reason);
        Assert.Contains("Volumul a fost montat și de un profil al cărui titular nu este cunoscut (EV-000017)", r.Reason);
    }

    /// <summary>Review R16B, 9: one hive that was collected twice is one profile; with two times it is another profile or an older copy of the same one, and both are said.</summary>
    [Fact]
    public void Two_copies_of_one_unknown_profile_are_not_several_profiles()
    {
        VolumeMount Unknown(string evidence, DateTimeOffset at) => new(MediaUsageRules.UnknownProfile, Braced, at, evidence);
        foreach (var known in new VolumeMount[][] { [], [new("ana", Braced, At)] })
        {
            var copies = Judge([.. known, Unknown("EV-000016", At), Unknown("EV-000017", At)]);
            Assert.DoesNotContain("multe profiluri", copies.Reason);
            Assert.Contains("n profil al cărui titular nu este cunoscut (EV-000016, EV-000017)", copies.Reason);
            var two = Judge([.. known, Unknown("EV-000016", At), Unknown("EV-000017", At.AddMinutes(3))]);
            Assert.Contains("ai multe profiluri ale căror titulari nu sunt cunoscuți (EV-000016, EV-000017), sau ", two.Reason);
            Assert.Contains("copii din momente diferite ale aceluiași profil", two.Reason);
        }
    }

    /// <summary>„No profile mounted it” is said only when the profiles were read and the volume of the stick is known.</summary>
    [Fact]
    public void What_was_not_read_is_not_told_as_a_mount_that_never_was()
    {
        Assert.Contains("nu se știe ce profil a montat volumul", Judge([], AtTheStation("ana")).Reason);
        var noLink = Assert.Single(MediaUsageRules.Attribute(Serial, [Arrival], new Dictionary<string, string>(), [new("ana", Braced, At)], []));
        Assert.Equal(UsageStatus.NotAttributable, noLink.Status);
        Assert.Contains("nu se poate spune ce profil l-a montat", noLink.Reason);
        Assert.Contains("Niciunul dintre profilurile citite nu a montat volumul.", Judge([new("ana", "{99999999-0000-0000-0000-000000000000}", At)]).Reason);
    }

    /// <summary>The finding of the case, from rows as the parsers write them.</summary>
    [Fact]
    public void The_finding_about_the_users_of_a_stick_keeps_a_mount_without_an_owner()
    {
        var found = Go(
        [
            Usb(Serial, 0, letter: "E"),
            Row("MountedVolume", 0, f: [("VolumeGuid", FromMountedDevices), ("Serial", Serial)]),
            Row("MountPoints2", 1, f: [("Account", MediaUsageRules.UnknownProfile), ("VolumeGuid", Braced)]),
        ]);
        var usage = One(found, "MEDIA-USAGE");
        Assert.Contains("Un profil al cărui titular nu este cunoscut", usage.Description);
        Assert.DoesNotContain(MediaUsageRules.UnknownProfile, usage.User);
    }
}
