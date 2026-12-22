using System;
using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>F8: a processor id is the same on every machine with that model, so with a placeholder board serial it cannot identify a station.</summary>
public sealed class HardwareIdTests
{
    private const string Cpu = "BFEBFBFF000906EA";
    private const string Uuid = "4C4C4544-0037-5A10-8052-B4C04F564433";

    private static string Old(string cpu, string board) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cpu + board)))[..16];

    [Fact]
    public void A_real_board_serial_gives_the_same_id_as_before_with_or_without_a_uuid()
    {
        Assert.Equal(Old(Cpu, "PM1A2B3C4D5E"), LicenseService.ComputeHardwareId(Cpu, "PM1A2B3C4D5E"));
        Assert.Equal(Old(Cpu, "PM1A2B3C4D5E"), LicenseService.ComputeHardwareId(Cpu, "PM1A2B3C4D5E", Uuid));
        Assert.Equal(Old("", "PM1A2B3C4D5E"), LicenseService.ComputeHardwareId("", "PM1A2B3C4D5E"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("To be filled by O.E.M.")]
    [InlineData("  to  BE filled by o.e.m.  ")]
    [InlineData("Default string")]
    [InlineData("None")]
    [InlineData("0")]
    [InlineData("0000000000")]
    [InlineData("FFFFFFFF")]
    [InlineData("11111111")]
    [InlineData("123456789")]
    public void A_placeholder_board_serial_needs_the_smbios_uuid(string board)
    {
        Assert.Throws<HardwareIdUnavailableException>(() => LicenseService.ComputeHardwareId(Cpu, board));
        var id = LicenseService.ComputeHardwareId(Cpu, board, Uuid);
        Assert.True(LicenseService.IsHardwareId(id));
        Assert.NotEqual(Old(Cpu, board), id);   // the id of such a station changes: a new licence is needed
        Assert.Equal(id, LicenseService.ComputeHardwareId(Cpu, board, "  " + Uuid.ToLowerInvariant() + " "));
        Assert.NotEqual(id, LicenseService.ComputeHardwareId(Cpu, board, "4C4C4544-0037-5A10-8052-B4C04F564434"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Default string")]
    [InlineData("not a uuid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF")]
    [InlineData("ffffffff-ffff-ffff-ffff-ffffffffffff")]
    [InlineData("11111111-1111-1111-1111-111111111111")]
    [InlineData("03000200-0400-0500-0006-000700080009")]
    [InlineData("12345678-1234-5678-90AB-CDDEEFAABBCC")]
    public void Without_a_real_second_factor_the_id_is_refused_with_a_message_for_the_operator(string? uuid)
    {
        var ex = Assert.Throws<HardwareIdUnavailableException>(() => LicenseService.ComputeHardwareId(Cpu, "Default string", uuid));
        Assert.Equal(LicenseService.HardwareIdPlaceholderMessage, ex.Message);
    }

    [Fact]
    public void The_notice_for_a_changed_id_asks_for_a_new_licence()
    {
        Assert.Contains("s-a schimbat", LicenseService.HardwareIdChangedNotice, StringComparison.Ordinal);
        Assert.Contains("licență nouă", LicenseService.HardwareIdChangedNotice, StringComparison.Ordinal);
    }
}
