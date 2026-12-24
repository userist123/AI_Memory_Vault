using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Review 2026-12-22: the tables exported as CSV wrote the commands and the registry values with the passwords in them.</summary>
public sealed class PasswordFreeCsvTests
{
    private const string Password = "Wq7TopSecret";

    private static string[] Written(Action<PasswordFreeCsv> write)
    {
        using var text = new StringWriter();
        write(new PasswordFreeCsv(text));
        return text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private static string Line(params string[] cells) => string.Join(",", cells.Select(MainViewModel.CsvCell));

    [Theory]
    [InlineData(@"net use Z: \\10.0.0.5\c$ Wq7TopSecret /user:LAB\user", @"/user:LAB\user")]
    [InlineData("net use Z: \\\\10.0.0.5\\c$ \"Wq7TopSecret, 2; \" /user:LAB\\user", @"/user:LAB\user")]      // a comma, a semicolon and quotation marks of its own
    [InlineData("Un proces nou.\r\nLinie de comandă: psexec \\\\10.0.0.5 -u user -p Wq7TopSecret cmd", "-u user")]
    public void A_password_of_a_command_is_not_written(string message, string stays)
    {
        var line = Assert.Single(Written(w => w.WriteLine(Line("2026-12-01 08:00:00 UTC", "4688", "Informație", "Security", "LAB-PC", message, "după"))));
        Assert.DoesNotContain(Password, line);
        Assert.Contains(SecretMask.Hidden, line);
        Assert.Contains(stays, line);
        Assert.StartsWith("2026-12-01 08:00:00 UTC,4688,Informație,Security,LAB-PC,", line);
        Assert.EndsWith(",după", line);
    }

    [Fact]
    public void The_registry_value_that_holds_a_password_is_not_written()
    {
        var lines = Written(w =>
        {
            w.WriteLine("Tip hive,Categorie,Cale cheie,Nume valoare,Date valoare,Nivel de suspiciune");
            w.WriteLine(Line("SOFTWARE", "Winlogon", @"HKLM\SOFTWARE\Winlogon", "DefaultPassword", Password, "Mediu"));
            w.WriteLine(Line("SOFTWARE", "Winlogon", @"HKLM\SOFTWARE\Winlogon", "DefaultPassword", "", "Mediu"));
            w.WriteLine(Line("SOFTWARE", "Winlogon", @"HKLM\SOFTWARE\Winlogon", "Shell", "explorer.exe", "Mediu"));
        });
        Assert.Equal(@"SOFTWARE,Winlogon,HKLM\SOFTWARE\Winlogon,DefaultPassword," + SecretMask.Hidden + ",Mediu", lines[1]);
        Assert.Equal(@"SOFTWARE,Winlogon,HKLM\SOFTWARE\Winlogon,DefaultPassword,,Mediu", lines[2]);
        Assert.Equal(@"SOFTWARE,Winlogon,HKLM\SOFTWARE\Winlogon,Shell,explorer.exe,Mediu", lines[3]);
    }

    [Fact]
    public void A_table_separated_by_semicolons_is_read_the_same_way()
    {
        var line = Assert.Single(Written(w => w.WriteLine("4688;\"net use Z: \\\\10.0.0.5\\c$ \"\"Wq7TopSecret\"\" /user:LAB\\user, apoi\";după".ToCharArray())));
        Assert.DoesNotContain(Password, line);
        Assert.StartsWith("4688;\"net use Z:", line);
        Assert.EndsWith(";după", line);
    }

    [Theory]
    [InlineData("a,b,,\"c;d\",\"spune \"\"da\"\"\",'=1+1")]
    [InlineData("")]
    [InlineData("\"o ghilimea fără pereche, a;b")]
    [InlineData("Oră (UTC),ID eveniment,Nivel,Sursă,Calculator,Mesaj")]
    public void A_line_without_a_password_is_written_as_it_came(string line)
    {
        using var text = new StringWriter();
        new PasswordFreeCsv(text).WriteLine(line);
        Assert.Equal(line + Environment.NewLine, text.ToString());
    }

    [Fact]
    public void An_option_hidden_from_formulas_is_still_read_as_an_option()
    {
        var line = Assert.Single(Written(w => w.WriteLine(Line("-u user -p Wq7TopSecret", "psexec \\\\10.0.0.5 -u user -p Wq7TopSecret; -x"))));
        Assert.DoesNotContain("\\\\10.0.0.5 -u user -p Wq7TopSecret", line);
        Assert.StartsWith("'-u user", line);   // still no formula for the spreadsheet
    }
}
