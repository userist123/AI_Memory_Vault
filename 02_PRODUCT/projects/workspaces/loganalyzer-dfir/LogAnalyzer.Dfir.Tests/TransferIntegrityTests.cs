using LogAnalyzer.Dfir.Registers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class TransferIntegrityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-tri").FullName;
    private string Register => Path.Combine(_dir, "transfers.json");

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    internal static TransferRow Row(string number) => new()
    {
        RegistrationNumber = number, DateTime = "2026-12-20 10:00", Direction = "ieșire", Source = "A", Destination = "B", Person = "op", MediumSerial = "S1",
        Content = "a.txt", Sha256 = new string('a', 64), Witness = "martor",
    };

    private void Add(string number) => Assert.DoesNotContain(TransferStore.Append(Row(number), Register, out _), i => i.IsError);

    [Fact]
    public void A_register_written_by_the_application_is_confirmed_and_a_change_from_outside_is_not()
    {
        Assert.True(TransferIntegrity.Check(Register).Confirmed);   // no register at all
        Add("TR-1"); Add("TR-2");
        Assert.True(TransferIntegrity.Check(Register).Confirmed);
        File.WriteAllText(Register, File.ReadAllText(Register).Replace("\"B\"", "\"C\""));
        Assert.False(TransferIntegrity.Check(Register).Confirmed);
        TransferVerifier.WriteAudit(new TransferVerification(), Register);   // a verification of the changed file does not bless it
        Assert.False(TransferIntegrity.Check(Register).Confirmed);
        Add("TR-3");   // nor does the next normal entry
        Assert.False(TransferIntegrity.Check(Register).Confirmed);
    }

    [Fact]
    public void A_file_typed_by_hand_is_not_confirmed()
    {
        File.WriteAllText(Register, "{\"schema_version\":\"1.0\",\"Rows\":[]}");
        var r = TransferIntegrity.Check(Register);
        Assert.False(r.Confirmed);
        Assert.Contains("NU este confirmat", r.Text);
    }
}

public sealed class TransferCancellationTests
{
    [Fact]
    public void A_cancellation_voids_both_entries_and_a_classified_output_without_approval_is_a_finding()
    {
        var first = TransferIntegrityTests.Row("TR-1");
        first.Classification = "SECRET";
        var reg = new TransferRegister { Rows = [first] };
        Assert.Contains(TransferChecks.Check(reg, null), f => f.RegistrationNumber == "TR-1" && f.Message.Contains("fără aprobarea"));

        reg.Rows.Add(TransferRegister.CancellationOf(first, "TR-2", new DateTime(2026, 12, 21, 9, 0, 0), "op", "martor", "rând greșit"));
        Assert.Equal("ANULAT prin TR-2", reg.StateOf(first));
        Assert.Equal("ANULARE a TR-1", reg.StateOf(reg.Rows[1]));
        Assert.Empty(reg.Effective);
        Assert.Empty(TransferChecks.Check(reg, null));
        Assert.DoesNotContain(reg.Validate(), i => i.IsError);
    }

    [Fact]
    public void The_line_says_how_many_of_the_transfers_were_compared()
    {
        var dir = Directory.CreateTempSubdirectory("la-pre").FullName;
        try
        {
            var rows = new List<TransferRow> { TransferIntegrityTests.Row("TR-1"), TransferIntegrityTests.Row("TR-2") };
            var check = LogAnalyzer.Dfir.Case.PreReportCheck.ForTransfer(TransferVerifier.Verify([rows[0]], rows, dir), rows);
            Assert.True(check.Partial);
            Assert.Contains("1 din 2 transferuri verificate; 1 fișier declarat", check.Line);
        }
        finally { Directory.Delete(dir, true); }
    }
}
