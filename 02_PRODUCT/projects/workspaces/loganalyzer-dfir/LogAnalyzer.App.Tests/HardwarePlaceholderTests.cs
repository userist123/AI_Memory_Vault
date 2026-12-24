using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Placeholder values are compared normalised; a real serial keeps its id; a value that could not be read is never called a placeholder.</summary>
public sealed class HardwarePlaceholderTests
{
    private const string Cpu = "BFEBFBFF000906EA";
    private const string Uuid = "4C4C4544-0037-5A10-8052-B4C04F564433";

    // vectors computed outside the application (sha256sum of processor id + serial), the computation of the licences already issued
    [Theory]
    [InlineData("PM1A2B3C4D5E", "3ED8CD8706B6505F")]
    [InlineData("CZC1234ABC", "1B6A6BBCE49303C9")]
    [InlineData(".M7X9K2.", "C30DEA2532229F0C")]
    public void A_real_serial_gives_exactly_the_same_hardware_id(string board, string id) =>
        Assert.Equal(id, LicenseService.ComputeHardwareId(Cpu, board, Uuid));

    [Theory]
    [InlineData("To be filled by O.E.M")]
    [InlineData("TO_BE_FILLED_BY_O.E.M.")]
    [InlineData("Not Defined")]
    [InlineData("Default_string")]
    [InlineData("Type2 - Board Serial Number")]
    [InlineData("Type2 - Board Serial Number1")]
    [InlineData("Board Serial Number")]
    [InlineData("Chassis Serial Number")]
    [InlineData("BSN12345678901234567")]
    [InlineData("12345678")]
    [InlineData("0123456789ABCDEF")]
    [InlineData("SN")]
    [InlineData(".")]
    [InlineData("-")]
    [InlineData("..")]
    [InlineData("x.x")]
    [InlineData("Empty")]
    [InlineData("No Asset Tag")]
    [InlineData("Unknow")]
    [InlineData("/0/0/")]
    public void Generic_firmware_texts_are_placeholders(string value) => Assert.True(LicenseService.IsPlaceholderBoardSerial(value));

    [Fact]
    public void A_uuid_that_could_not_be_read_is_reported_as_unreadable()
    {
        var ex = Assert.Throws<HardwareIdUnavailableException>(() => LicenseService.ComputeHardwareId(Cpu, "Default string", null));
        Assert.Equal(LicenseService.HardwareIdUnavailableMessage, ex.Message);
    }

    [Fact]
    public void A_wmi_read_is_retried_before_it_counts_as_failed()
    {
        int calls = 0, pauses = 0;
        Assert.Equal("v", LicenseService.ReadWithRetry(() => ++calls < 3 ? null : "v", _ => pauses++));
        Assert.Equal((3, 2), (calls, pauses));
        calls = 0;
        Assert.Null(LicenseService.ReadWithRetry(() => { calls++; return null; }, _ => { }));
        Assert.Equal(3, calls);
        calls = 0;
        Assert.Equal("", LicenseService.ReadWithRetry(() => { calls++; return ""; }, _ => { }));   // an empty value is an answer
        Assert.Equal(1, calls);
    }
}
