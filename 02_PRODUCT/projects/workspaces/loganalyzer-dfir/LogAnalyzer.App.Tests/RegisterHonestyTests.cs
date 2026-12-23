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
