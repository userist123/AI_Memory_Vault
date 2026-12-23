using System;
using System.IO;
using System.Linq;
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

    /// <summary>T11-14: the question about a writing that cannot be undone came first and the refusal after it.</summary>
    [Fact]
    public void Everything_the_register_refuses_is_said_before_the_question()
    {
        var source = SmallScreenPagesTests.Source("ViewModels", "TransferViewModel.cs");
        int check = source.IndexOf("Refused(TransferStore.Check(row, _path)) is { } refusal) { Refuse(refusal); return; }", StringComparison.Ordinal);
        int question = source.IndexOf("Confirm(Confirmation(row))", StringComparison.Ordinal);
        Assert.True(check > 0 && check < question);

        Assert.Equal("Transferul NU a fost înregistrat: lipsește martorul; lipsește destinația.", TransferViewModel.Refused(
            [new RegisterIssue("Registru transferuri", 1, "lipsește martorul"), new("Registru transferuri", 1, "un avertisment", false), new("Registru transferuri", 1, "lipsește destinația"), new("Registru transferuri", 1, "lipsește martorul")]));
        Assert.Null(TransferViewModel.Refused([new RegisterIssue("Registru transferuri", 1, "un avertisment", false)]));
    }

    [Fact]
    public void The_question_says_that_the_approval_is_missing_only_when_classified_files_leave_without_it()
    {
        static string Asked(string classification, string direction, string approver) =>
            TransferViewModel.Confirmation(new TransferRow { RegistrationNumber = "TR-1", Classification = classification, Direction = direction, Approver = approver });
        const string missing = "Atenție: aprobarea șefului structurii nu este completată";
        Assert.Contains(missing, Asked("SECRET", "ieșire", ""));
        Assert.DoesNotContain(missing, Asked("SECRET", "ieșire", "Marin Radu"));
        Assert.DoesNotContain(missing, Asked("SECRET", "intrare", ""));
        Assert.DoesNotContain(missing, Asked("", "ieșire", ""));
    }

    [Fact]
    public void The_form_asks_for_the_approval_when_the_register_will_ask_for_it()
    {
        // only the two properties: the constructor needs a Windows dispatcher
        var vm = (TransferViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TransferViewModel));
        var told = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TransferViewModel.ApprovalNeeded)) told++; };
        vm.Direction = "ieșire";
        vm.Classification = "nemarcat";
        Assert.False(vm.ApprovalNeeded);
        vm.Classification = "SECRET";
        Assert.True(vm.ApprovalNeeded);
        vm.Direction = "intrare";
        Assert.False(vm.ApprovalNeeded);
        Assert.Equal(4, told);

        var page = SmallScreenPagesTests.Page("TransferRegisterView");
        var fields = page.Descendants().Where(e => e.Name.LocalName == "TextBox" && ((string?)e.Attribute("Text") ?? "").Contains("Binding Approver,")).ToList();
        Assert.Equal(2, fields.Count);
        var asked = Assert.Single(fields, f => !f.Ancestors().Any(a => a.Name.LocalName == "Expander"));   // seen at „Simplu” too
        Assert.Contains(asked.Ancestors(), a => ((string?)a.Attribute("Visibility") ?? "").Contains("Binding ApprovalNeeded"));
        var optional = fields.Single(f => f != asked);   // one of the two at a time
        Assert.Contains(optional.Parent!.Descendants(), d => d.Name.LocalName == "DataTrigger" && (string?)d.Attribute("Binding") == "{Binding ApprovalNeeded}" && (string?)d.Attribute("Value") == "True");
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
