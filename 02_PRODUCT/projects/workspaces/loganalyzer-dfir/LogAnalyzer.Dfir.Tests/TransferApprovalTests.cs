using LogAnalyzer.Dfir.Registers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T11-14: the approval of the head of the structure is asked for classified files that leave, and what the register refuses is known before anything is written.</summary>
public sealed class TransferApprovalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-appr-" + Guid.NewGuid().ToString("N"));
    private string Register => Path.Combine(_dir, "transfers.json");
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static TransferRow Row(string number, string classification, string direction) => new()
    {
        RegistrationNumber = number, DateTime = "2026-12-23 10:00", Classification = classification, Direction = direction, Source = "Structura A", SourceStation = "LAB-PC",
        Destination = "Structura B", Person = "Ion Popescu", Witness = "Ana Ionescu", MediumType = "USB", MediumSerial = "S1", Content = "a.txt", Sha256 = new string('A', 64),
    };

    private static bool Asked(TransferRegister register, int line) => register.Validate().Any(i => i.Line == line && i.Message == TransferRegister.ApprovalMissing);

    [Theory]
    [InlineData("SECRET", "ieșire", true)]
    [InlineData("secret de serviciu", "ieșire", true)]
    [InlineData("SECRET", "intrare", false)]
    [InlineData("", "ieșire", false)]
    [InlineData("", "intrare", false)]
    public void The_approval_is_asked_only_for_classified_files_that_leave(string classification, string direction, bool asked)
    {
        Assert.Equal(asked, TransferRegister.NeedsApproval(classification, direction));
        var register = new TransferRegister { Rows = [Row("T-1", classification, direction)] };
        Assert.Equal(asked, Asked(register, 1));
        register.Rows[0].Approver = "Marin Radu";
        Assert.False(Asked(register, 1));
    }

    [Fact]
    public void A_cancelled_transfer_and_its_cancellation_need_no_approval()
    {
        var left = Row("T-1", "SECRET", "ieșire");
        var register = new TransferRegister { Rows = [left, TransferRegister.CancellationOf(left, "T-2", new DateTime(2026, 12, 23, 11, 0, 0), "Ion Popescu", "Ana Ionescu", "greșeală"), Row("T-3", "SECRET", "ieșire")] };
        Assert.Equal((false, false, true), (Asked(register, 1), Asked(register, 2), Asked(register, 3)));
    }

    [Fact]
    public void What_the_register_refuses_is_known_without_writing_anything()
    {
        using var nobody = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        var incomplete = Row("T-1", "", "ieșire");
        incomplete.Destination = incomplete.Witness = "";
        var said = TransferStore.Check(incomplete, Register);
        Assert.True(said.Count(i => i.IsError) >= 2);
        Assert.False(File.Exists(Register));
        Assert.Equal(said, TransferStore.Append(incomplete, Register, out _));   // the same rules, not a copy of them
        Assert.False(File.Exists(Register));

        Assert.DoesNotContain(TransferStore.Check(Row("T-1", "", "ieșire"), Register), i => i.IsError);
        Assert.DoesNotContain(TransferStore.Append(Row("T-1", "", "ieșire"), Register, out _), i => i.IsError);
        Assert.Contains(TransferStore.Check(Row("T-1", "", "ieșire"), Register), i => i.IsError);   // the number is taken
    }
}
