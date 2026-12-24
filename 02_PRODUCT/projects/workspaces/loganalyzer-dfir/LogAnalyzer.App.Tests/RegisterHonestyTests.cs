using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T6, findings 5, 6, 7, 13, 28, 29, 30: the registers keep the names whole and promise only what is on the paper.</summary>
public sealed class RegisterHonestyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-reg-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private UsersRegisterViewModel Users() => new(Path.Combine(_dir, UsersRegister.DefaultFileName));

    private static UsersRegister Register(params UserRow[] rows) => new() { Rows = [.. rows] };

    [Fact]
    public void Rows_that_are_not_in_the_file_are_never_said_to_match_it()
    {
        var path = Path.Combine(_dir, UsersRegister.DefaultFileName);
        Assert.DoesNotContain(RegisterStore.Save(Register(new UserRow { Person = "Ion Popescu", Accounts = "ion" }), path, out _, who: "test"), i => i.IsError);
        var same = RegisterReportPdf.Integrity(path, Register(new UserRow { Person = "Ion Popescu", Accounts = "ion" }));
        Assert.Contains("coincide", same.AuditLine);
        var more = RegisterReportPdf.Integrity(path, Register(new UserRow { Person = "Ion Popescu", Accounts = "ion" }, new UserRow { Person = "Ana Pop", Accounts = "ana" }));
        Assert.StartsWith(RegisterReportPdf.NotTheFile, more.AuditLine);
        Assert.DoesNotContain("coincide", more.AuditLine);
        Assert.Equal("", more.Sha256);
    }

    [Theory]
    [InlineData(1250)]
    [InlineData(65001)]
    [InlineData(1200)]
    public void A_csv_keeps_the_romanian_names_in_every_encoding_excel_writes(int codePage)
    {
        var name = codePage == 1250 ? "Ştefănescu Ţuţu Mărgineanu Bălan" : "Ștefănescu Țuțu Mărgineanu Bălan";   // 1250 holds only the cedilla forms
        var encoding = codePage == 1250 ? CodePagesEncodingProvider.Instance.GetEncoding(1250)! : codePage == 1200 ? Encoding.Unicode : new UTF8Encoding(false);
        var csv = Path.Combine(_dir, "oameni.csv");
        File.WriteAllBytes(csv, [.. (codePage == 1200 ? encoding.GetPreamble() : []), .. encoding.GetBytes($"Persoana;Conturi\n{name};ion\n")]);
        var vm = Users();
        vm.ImportFile(csv);
        Assert.Equal(name, vm.Rows()[0][0]);
        Assert.Contains(codePage == 1250 ? "citit ca Windows-1250" : codePage == 1200 ? "citit ca UTF-16" : "citit ca UTF-8", vm.Status);
    }

    [Fact]
    public void A_letter_that_excel_itself_lost_refuses_the_row()
    {
        var text = RegisterText.Decode(CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes("Ion Popescu;ion\nȘtefan Moț;stefan\nBălan;b"), out _);
        var r = RegisterImport.Text(new UsersRegister(), text);
        Assert.Equal((2, 1), (r.RowsAccepted, r.RowsRejected));
    }

    [Fact]
    public void A_character_that_was_not_read_never_enters_a_register()
    {
        var vm = Users();
        vm.ImportText("Ion Popescu\tion\n\uFFFDtef\uFFFDnescu\tana", "test");
        Assert.Single(vm.Rows());
        Assert.Contains(vm.Issues, i => i.Contains("2") && i.Contains("nu au putut fi citite"));
        var path = Path.Combine(_dir, "x.json");
        Assert.Contains(RegisterStore.Save(Register(new UserRow { Person = "B\uFFFDlan", Accounts = "b" }), path, out _, who: "test"), i => i.IsError);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_column_named_otherwise_is_recognised_or_named_and_asked_about()
    {
        var vm = Users();
        vm.Confirm = q => throw new InvalidOperationException("nothing is lost: " + q);
        vm.ImportText("Nume;Cont;VALABILA PANA LA\nIon Popescu;ion;14.05.2025", "test");
        Assert.Equal("2025-05-14", vm.Rows()[0][5]);

        string? asked = null;
        var other = Users();
        other.Confirm = q => { asked = q; return false; };
        other.ImportText("Persoana;Conturi;Scadența\nIon Popescu;ion;14.05.2025", "test");
        Assert.Contains("„Scadența”", asked);
        Assert.Empty(other.Rows());
        Assert.Contains(other.Issues, i => i.Contains("coloana „Scadența” nu a fost recunoscută și nu a fost citită"));
        other.Confirm = _ => true;
        other.ImportText("Persoana;Conturi;Scadența\nIon Popescu;ion;14.05.2025", "test");
        Assert.Single(other.Rows());
    }

    [Fact]
    public void The_empty_csv_names_every_column_and_its_example_line_is_left_out()
    {
        var vm = Users();
        var path = Path.Combine(_dir, "gol.csv");
        File.WriteAllText(path, RegisterImport.EmptyCsv(new UsersRegister(), LogAnalyzer.UI.Views.ColumnLabels.For), new UTF8Encoding(true));
        var text = File.ReadAllText(path);
        foreach (var c in UsersRegister.ColumnNames) Assert.Contains(LogAnalyzer.UI.Views.ColumnLabels.For(c), text);
        vm.Confirm = q => throw new InvalidOperationException(q);
        vm.ImportFile(path);
        Assert.Empty(vm.Rows());
        File.AppendAllText(path, "Ion Popescu;ion\r\n");
        vm.ImportFile(path);
        Assert.Equal("Ion Popescu", Assert.Single(vm.Rows())[0]);
    }

    [Fact]
    public void An_account_of_two_persons_is_named_on_both_rows_and_attributed_to_neither()
    {
        var reg = Register(new UserRow { Person = "Ion Popescu", Accounts = "RETEA\\m.ionescu" }, new UserRow { Person = "Maria Ionescu", Accounts = "m.ionescu" },
            new UserRow { Person = "Ana Pop", Accounts = "ana" });
        var shared = reg.Validate().Where(i => i.Message.Contains("mai multe persoane")).ToList();
        Assert.Equal([1, 2], shared.Select(i => i.Line));
        Assert.All(shared, i => Assert.True(!i.IsError && i.Message.Contains("Ion Popescu") && i.Message.Contains("Maria Ionescu")));
        Assert.Null(reg.PersonOf("RETEA\\m.ionescu"));
        Assert.Null(reg.PersonOf("m.ionescu"));
        Assert.Equal("Ana Pop", reg.PersonOf("LAB-PC\\ana"));
    }

    [Fact]
    public void Printing_with_unsaved_rows_asks_first()
    {
        var vm = Users();
        var asked = 0;
        vm.ImportText("Ion Popescu\tion", "test");
        vm.AskBeforePrint = _ => { asked++; return MessageBoxResult.Cancel; };
        Assert.False(vm.ReadyToPrint());
        Assert.Equal("Nu s-a tipărit nimic.", vm.Status);
        vm.AskBeforePrint = _ => { asked++; return MessageBoxResult.No; };
        Assert.True(vm.ReadyToPrint());
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(2, asked);
    }
}
