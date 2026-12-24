using System;
using System.Collections.Generic;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The registration number an alert of the monitor may rely on: the journal is a file every account may write, so without the sealed audit nothing is proven.</summary>
public class DeviceMonitorProvenNumberTests
{
    private const string Id = "SN|1234:ABCD|FAKE;1";

    private static DeviceAuditReading Audit(bool chainValid, string? number) =>
        new(chainValid, number is null ? new Dictionary<string, string>() : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [OperationAudit.DeviceField(Id)] = number }, [], 0);

    [Fact]
    public void A_sealed_audit_that_cannot_be_read_or_does_not_verify_proves_no_number_and_the_reason_is_given()
    {
        var (number, why) = DeviceMonitorViewModel.ProvenNumber("RN-1", Id, null);
        Assert.Equal("", number);
        Assert.Contains("nu a putut fi citit", why);

        (number, why) = DeviceMonitorViewModel.ProvenNumber("RN-1", Id, Audit(chainValid: false, "RN-1"));
        Assert.Equal("", number);
        Assert.Contains("nu trece verificarea", why);

        // so the medium is alerted as one without a proven number, never silenced by the journal
        Assert.Equal(DeviceAlertSeverity.Critical, DeviceMonitorRules.Decide(DeviceClass.UsbStorage, "", number, isolated: false).Severity);
    }

    [Fact]
    public void A_readable_audit_proves_only_the_number_it_holds()
    {
        Assert.Equal(("RN-1", ""), DeviceMonitorViewModel.ProvenNumber("RN-1", Id, Audit(true, "RN-1")));
        Assert.Equal(("", ""), DeviceMonitorViewModel.ProvenNumber("RN-1", Id, Audit(true, "RN-2")));
        Assert.Equal(("", ""), DeviceMonitorViewModel.ProvenNumber("RN-1", Id, Audit(true, null)));
    }
}
