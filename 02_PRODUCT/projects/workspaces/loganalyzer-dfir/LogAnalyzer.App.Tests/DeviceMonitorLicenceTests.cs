using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;
using LicenseService = LogAnalyzer.Core.Services.LicenseService;

namespace LogAnalyzer.App.Tests;

/// <summary>An expired licence: the monitor goes on (it protects the station), a registration number is refused like every other change.</summary>
[Collection("LicenseGate")]
public sealed class DeviceMonitorLicenceTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly PnpSnapshotEntry Stick = new(@"USBSTOR\Disk&Ven_Fake&Prod_Stick_3.0&Rev_1.00\FAKESN0001&0", "Fake Stick USB Device", "DiskDrive", "(Unități de disc standard)", @"USBSTOR\DiskFake____Stick_3.0", "disk", 0);

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Directory.CreateTempSubdirectory("la-monlic-").FullName;

    public void Dispose()
    {
        LicenseGate.Configure(null);
        LicenseGate.Refusal = null;
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void LicenceUntil(DateTime day)
    {
        const string station = "ABCD1234EFAB5678";
        const StationPosture posture = StationPosture.Standalone;
        var file = Path.Combine(_dir, "license.lic");
        File.WriteAllText(file, LicenseService.SignV2(_key, station, day, LicenseFeatures.ModuleId(posture), "Unitatea X", LicenseFeatures.DefaultFor(posture), "LIC-GATE"));
        var service = new LicenseService([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], file, () => station, posture);
        service.CheckSaved();
        LicenseGate.Configure(service);
    }

    [Fact]
    public async Task The_monitor_goes_on_and_the_registration_number_is_refused_with_the_reason()
    {
        var audited = new List<string>();
        var present = new List<PnpSnapshotEntry>();
        var now = T0;
        using var vm = new DeviceMonitorViewModel(() => present.ToList(), _ => new Dictionary<string, MediumInfo>(), (ev, _) => { lock (audited) audited.Add(ev); return null; },
            new DeviceJournal(), _ => null, isolated: true, () => now);
        LicenceUntil(new DateTime(2020, 1, 1));
        await vm.StartAsync(eventsAvailable: true);
        present.Add(Stick);
        now = T0.AddMinutes(1);
        await vm.RefreshAsync(initial: false);
        Assert.Contains(OperationAudit.DeviceFirstSeen, audited);
        var row = Assert.Single(vm.Rows);

        row.RegistrationNumber = "RN-1";
        Assert.Equal("", row.RegistrationNumber);
        Assert.StartsWith("Numărul de înregistrare nu s-a schimbat.", vm.Problem);
        Assert.Contains("doar citire", vm.Problem);
        Assert.DoesNotContain(OperationAudit.DeviceRegistrationChanged, audited);

        LicenceUntil(new DateTime(2099, 1, 1));
        row.RegistrationNumber = "RN-1";
        Assert.Equal("RN-1", row.RegistrationNumber);
        Assert.Contains(OperationAudit.DeviceRegistrationChanged, audited);
    }
}
