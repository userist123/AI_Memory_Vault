using System;
using System.IO;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T6-1: what belongs to one transfer does not pass to the next one, and nothing is written unseen.</summary>
public sealed class TransferOneActTests
{
    [Fact]
    public void The_confirmation_names_every_field_and_the_line_beside_the_button_the_hidden_ones()
    {
        var row = new TransferRow
        {
            RegistrationNumber = "TR-1", DateTime = "2026-12-23 10:00", Direction = "ieșire", Source = "Structura A", SourceStation = "LAB-PC", Destination = "Structura B",
            DestinationStation = "LAB-PC2", Person = "Ion Popescu", PersonFunction = "Ofițer", Witness = "Ana Ionescu", Approver = "Marin Radu", MediumType = "USB",
            MediumSerial = "S1", MediumRegistration = "M-7", Content = "a.txt", Copies = "3", Notes = "urgent", Classification = "SECRET",
        };
        var text = TransferViewModel.Confirmation(row);
        foreach (var value in new[] { "TR-1", "2026-12-23 10:00", "ieșire", "Structura A", "LAB-PC", "Structura B", "LAB-PC2", "Ion Popescu", "Ofițer", "Ana Ionescu",
                                      "Marin Radu", "USB", "S1", "M-7", "a.txt", "Număr de copii: 3", "urgent", "SECRET" })
            Assert.Contains(value, text);

        Assert.Equal("Se scriu și: aprobat de Marin Radu, număr de copii: 3.", TransferViewModel.Hidden("Marin Radu", "3", "", "", "", ""));
        Assert.Equal("", TransferViewModel.Hidden("", "", "", "", "", ""));
    }

    /// <summary>The page itself needs a Windows dispatcher, so the emptying after a transfer is read in its source.</summary>
    [Fact]
    public void The_approver_the_witness_the_copies_and_the_classification_are_emptied_after_a_transfer()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "LogAnalyzer.slnx"))) dir = dir.Parent;
        var source = File.ReadAllText(Path.Combine(dir.FullName, "LogAnalyzer.App", "ViewModels", "TransferViewModel.cs"));
        var after = source[source.IndexOf("TransferStore.Append(row, _path", StringComparison.Ordinal)..source.IndexOf("a fost înregistrat. {channel.Message}", StringComparison.Ordinal)];
        Assert.Contains("Approver = Witness = Copies = PersonFunction = \"\";", after);
        Assert.Contains("Classification = MediumLevel();", after);
    }
}

/// <summary>T6-30: the form names the person, not the account.</summary>
public sealed class TransferPersonTests
{
    [Fact]
    public void The_person_is_the_name_the_users_register_knows_for_the_account()
    {
        using var nobody = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        var users = new UsersRegister { Rows = [new UserRow { Person = "Ion Popescu", Accounts = LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified }] };
        Assert.Equal("Ion Popescu", TransferViewModel.DefaultPerson(users));
        Assert.Equal(LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified, TransferViewModel.DefaultPerson(new UsersRegister()));
    }
}
