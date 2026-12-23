using System;
using System.Diagnostics;
using System.Linq;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review R13B: a password that is recognised is readable nowhere, a second command never disappears behind the mask, an ordinary word stays. Every command line here is invented.</summary>
public sealed class SecretFormsTests
{
    private const string M = "•••";

    /// <summary>Also a second time: a text passes the mask again in the outputs, and must not change any more.</summary>
    private static void Hides(string input, string expected)
    {
        Assert.Equal(expected, SecretMask.Apply(input));
        Assert.Equal(expected, SecretMask.Apply(expected));
    }

    /// <summary>cmd knows only „"” as a quotation mark: what stands after an operator between others is a second command.</summary>
    [Theory]
    [InlineData(@"cmd /c net user admin 'x & C:\Users\Public\evil.exe & rem '", "cmd /c net user admin " + M + @" & C:\Users\Public\evil.exe & rem '")]
    [InlineData(@"cmd /c net user admin “x & C:\Users\Public\evil.exe & rem ”", "cmd /c net user admin " + M + @" & C:\Users\Public\evil.exe & rem ”")]
    [InlineData(@"C:\Windows\System32\cmd.exe /d /c net user admin 'x & evil & rem '", @"C:\Windows\System32\cmd.exe /d /c net user admin " + M + " & evil & rem '")]
    [InlineData("cmd /c \"net user admin 'x & evil & rem '\"", "cmd /c \"net user admin " + M + " & evil & rem '\"")]
    [InlineData("cmd /c net user admin x&evil", "cmd /c net user admin " + M + "&evil")]
    [InlineData(@"cmd /c tool password='x & C:\Users\Public\evil.exe & rem '", "cmd /c tool password=" + M + @" & C:\Users\Public\evil.exe & rem '")]
    [InlineData("cmd /c $password = 'x & evil & rem '", "cmd /c $password = " + M + " & evil & rem '")]
    [InlineData("cmd /c net user admin 'x & net user b Parola1 & rem '", "cmd /c net user admin " + M + " & net user b " + M + " & rem '")]
    [InlineData(@"Comandă: cmd /c net user admin 'x & C:\Users\Public\evil.exe & rem '", "Comandă: cmd /c net user admin " + M + @" & C:\Users\Public\evil.exe & rem '")]
    [InlineData("cmd /c net user admin \"\"x & evil & rem \"\"", "cmd /c net user admin " + M + " & evil & rem \"\"")]
    [InlineData("cmd /c tool password=\"\"x & evil & rem \"\"", "cmd /c tool password=" + M + " & evil & rem \"\"")]
    [InlineData("Comandă: cmd /c net user admin \"\"x & C:\\Users\\Public\\evil.exe & rem \"\"", "Comandă: cmd /c net user admin " + M + " & C:\\Users\\Public\\evil.exe & rem \"\"")]
    // between „"” an operator is a letter of the password; PowerShell takes ' too
    [InlineData("net user ana \"\"Parola1\"\" /add", "net user ana " + M + " /add")]
    [InlineData("cmd /c net user admin \"x & y\" /add", "cmd /c net user admin " + M + " /add")]
    [InlineData("net user ana 'Par ola 1' /add", "net user ana " + M + " /add")]
    [InlineData("net user ana 'Par&ola 1' /add", "net user ana " + M + "&" + M + " /add")]
    // PowerShell runs what „$(…)” holds inside „"”, not inside „'”
    [InlineData("powershell net user admin \"x$(C:\\Users\\Public\\evil.exe)\"", "powershell net user admin " + M + "$(C:\\Users\\Public\\evil.exe)\"")]
    [InlineData("net user admin \"x$(net user b Parola1)\" /add", "net user admin " + M + "$(net user b " + M + ")\" /add")]
    [InlineData("$password = \"x$(evil)y\"", "$password = " + M + "$(evil)" + M)]
    [InlineData("tool -p 'x$(da)y'", "tool -p " + M)]
    [InlineData("tool -p \"Pa$(rola1\"", "tool -p " + M + "$(" + M)]
    [InlineData("net user admin \"x$(C:\\Users\\Public\\evil.exe \"a\")\"", "net user admin " + M + "$(C:\\Users\\Public\\evil.exe \"a\")\"")]
    [InlineData("net user admin \"x$(& \"C:\\Users\\Public\\evil.exe\")\"", "net user admin " + M + "$(& \"C:\\Users\\Public\\evil.exe\")\"")]
    [InlineData("cmd /c net user ana Parola1 2>&1", "cmd /c net user ana " + M + " 2>&1")]
    public void A_second_command_stays_readable_whatever_marks_stand_around_it(string input, string expected) => Hides(input, expected);

    /// <summary>A task, a shortcut and a jump list keep the program and its arguments in two fields.</summary>
    [Theory]
    [InlineData(@"C:\Windows\System32\net.exe", "user ana Parola1 /add", "user ana " + M + " /add")]
    [InlineData("net", @"use Z: \\10.0.0.5\d Parola1", @"use Z: \\10.0.0.5\d " + M)]
    [InlineData(@"C:\Program Files\7-Zip\7z.exe", "a -pParola1 a.7z x", "a -p" + M + " a.7z x")]
    [InlineData("\"C:\\Program Files\\7-Zip\\7z.exe\"", "a -pParola1 a.7z x", "a -p" + M + " a.7z x")]
    [InlineData("cmd.exe", "/c net user admin 'x & evil & rem '", "/c net user admin " + M + " & evil & rem '")]
    [InlineData("%comspec%", "/c net user admin x&evil", "/c net user admin " + M + "&evil")]
    [InlineData("cmd.exe", "/c \"net user ana Parola1 /add\"", "/c \"net user ana " + M + " /add\"")]
    [InlineData("notepad.exe", "user ana cuvinte /add", "user ana cuvinte /add")]
    [InlineData("forfiles.exe", "/p logs /m *.log", "/p logs /m *.log")]
    [InlineData("", "--password Parola1", "--password " + M)]
    [InlineData(null, null, "")]
    public void The_arguments_are_read_with_their_program(string? program, string? arguments, string expected) => Assert.Equal(expected, SecretMask.Arguments(program, arguments));

    [Theory]
    [InlineData(@"Command=C:\Windows\System32\net.exe; ActionType=Exec; Arguments=user ana Parola1 /add; Author=LAB\user", @"Command=C:\Windows\System32\net.exe; ActionType=Exec; Arguments=user ana " + M + @" /add; Author=LAB\user")]
    [InlineData(@"AppId=1; Arguments=use Z: \\10.0.0.5\d Parola1; LnkTarget=C:\Windows\System32\net.exe", @"AppId=1; Arguments=use Z: \\10.0.0.5\d " + M + @"; LnkTarget=C:\Windows\System32\net.exe")]
    [InlineData(@"<Exec><Command>net.exe</Command><Arguments>user ana Parola1 /add</Arguments></Exec>", "<Exec><Command>net.exe</Command><Arguments>user ana " + M + " /add</Arguments></Exec>")]
    [InlineData(@"Command=C:\x\agent.exe; Arguments=user ana cuvinte /add", @"Command=C:\x\agent.exe; Arguments=user ana cuvinte /add")]
    public void A_quote_of_the_two_fields_is_read_the_same_way(string input, string expected) => Hides(input, expected);

    /// <summary>A command that was cut before it came here has lost the mark that ends the password.</summary>
    [Theory]
    [InlineData("ConvertTo-SecureString \"Parola1Lung…", "ConvertTo-SecureString " + M)]
    [InlineData("ConvertTo-SecureString \"Parola1 Lung", "ConvertTo-SecureString " + M)]
    [InlineData("$password = 'Paro…", "$password = " + M)]
    [InlineData("comandă: $password = 'Par ola…; comandă: tool 'x'", "comandă: $password = " + M + "; comandă: tool 'x'")]
    [InlineData("https://ana:Paro…", "https://ana:" + M + "…")]
    [InlineData("curl https://ana:Paro", "curl https://ana:" + M)]
    [InlineData("http://srv.lab:8080", "http://srv.lab:8080")]
    [InlineData("http://srv.lab:80…", "http://srv.lab:80…")]
    [InlineData("$password = \"Par…ola1\"; x", "$password = " + M + "; x")]
    public void A_cut_command_shows_no_half_of_a_password(string input, string expected) => Hides(input, expected);

    [Theory]
    [InlineData("echo Parola1 | \"C:\\Program Files\\AnyDesk\\AnyDesk.exe\" --set-password _full_access", "echo " + M + " | \"C:\\Program Files\\AnyDesk\\AnyDesk.exe\" --set-password _full_access")]
    [InlineData(@"cmd /c echo Parola1|C:\x\AnyDesk.exe --set-password", "cmd /c echo " + M + @"|C:\x\AnyDesk.exe --set-password")]
    [InlineData("'Parola1' | anydesk.exe --set-password", M + " | anydesk.exe --set-password")]
    [InlineData("echo Parola1 | docker login -u ana --password-stdin reg.lab", "echo " + M + " | docker login -u ana --password-stdin reg.lab")]
    [InlineData("([ADSI]\"WinNT://./ana,user\").SetPassword('Parola1')", "([ADSI]\"WinNT://./ana,user\").SetPassword(" + M + ")")]
    [InlineData("$u.psbase.Invoke(\"SetPassword\", \"Parola1\")", "$u.psbase.Invoke(\"SetPassword\", " + M + ")")]
    [InlineData("$u.ChangePassword('Parola1','Parola2')", "$u.ChangePassword(" + M + "," + M + ")")]
    [InlineData("netdom join PC01 /domain:lab /userd:ana /pd:Parola1", "netdom join PC01 /domain:lab /userd:ana /pd:" + M)]
    [InlineData("netdom join PC01 /domain:lab /userd:ana /passwordd:Parola1 /reboot", "netdom join PC01 /domain:lab /userd:ana /passwordd:" + M + " /reboot")]
    [InlineData("ParameterBinding(ConvertTo-SecureString): name=\"String\"; value=\"Par ola1\"", "ParameterBinding(ConvertTo-SecureString): name=\"String\"; value=\"" + M + "\"")]
    [InlineData("ParameterBinding(ConvertTo-SecureString): name=\"String\"; value=\"Parola1\"\nParameterBinding(ConvertTo-SecureString): name=\"AsPlainText\"; value=\"True\"",
        "ParameterBinding(ConvertTo-SecureString): name=\"String\"; value=\"" + M + "\"\nParameterBinding(ConvertTo-SecureString): name=\"AsPlainText\"; value=\"True\"")]
    [InlineData("Start-Process net -ArgumentList 'user ana Parola1 /add'", "Start-Process net -ArgumentList 'user ana " + M + " /add'")]
    [InlineData("Start-Process net.exe -ArgumentList 'user','ana','Parola1','/add' -NoNewWindow", "Start-Process net.exe -ArgumentList 'user','ana','" + M + "','/add' -NoNewWindow")]
    [InlineData("Start-Process -FilePath \"net.exe\" -ArgumentList @('user', 'ana', 'Parola1', '/add') -Wait", "Start-Process -FilePath \"net.exe\" -ArgumentList @('user', 'ana', '" + M + "', '/add') -Wait")]
    [InlineData("Start-Process -ArgumentList 'user ana Parola1 /add' -FilePath net", "Start-Process -ArgumentList 'user ana " + M + " /add' -FilePath net")]
    [InlineData("saps net 'user ana Parola1 /add'", "saps net 'user ana " + M + " /add'")]
    [InlineData("Start-Process 7z 'a x.7z -pParola1'", "Start-Process 7z 'a x.7z -p" + M + "'")]
    [InlineData("net use Z: https://dav.lab/x Parola1 /user:ana", "net use Z: https://dav.lab/x " + M + " /user:ana")]
    [InlineData("$adminPass = \"Parola1\"", "$adminPass = " + M)]
    [InlineData("netsh wlan set hostednetwork mode=allow ssid=lab key=Parola1", "netsh wlan set hostednetwork mode=allow ssid=lab key=" + M)]
    [InlineData("netsh wlan set profileparameter name=\"lab\" keyMaterial=\"Par ola1\"", "netsh wlan set profileparameter name=\"lab\" keyMaterial=" + M)]
    [InlineData("CommandLine=net user ana Parola1 /add", "CommandLine=net user ana " + M + " /add")]
    [InlineData("unzip -P Parola1 a.zip", "unzip -P " + M + " a.zip")]
    [InlineData("smbclient //10.0.0.5/d -U ana%Parola1", "smbclient //10.0.0.5/d -U ana%" + M)]
    [InlineData("smbclient -U 'LAB/ana%Par ola1' //10.0.0.5/d", "smbclient -U 'LAB/ana%" + M + "' //10.0.0.5/d")]
    public void The_forms_of_the_review_are_hidden(string input, string expected) => Hides(input, expected);

    /// <summary>An innocent word that is hidden is a fact the reader loses.</summary>
    [Theory]
    [InlineData("tool -p conf.xml")]
    [InlineData("tool -p payload.ps1")]
    [InlineData("rundll32 -p evil.dll,Run")]
    [InlineData("ffmpeg -i a.mp4 -pass 1 -passlogfile b.log c.mp4")]
    [InlineData("a rulat net user ana la 12:33, apoi a ieșit")]
    [InlineData("a rulat net user ana la 2026-12-22 12:33")]
    [InlineData("WerFault.exe -u -p 12345678 -s 123")]
    [InlineData("netsh wlan show profile name=lab key=clear")]
    [InlineData("netdom join PC01 /domain:lab /userd:ana /passwordd:*")]
    [InlineData("echo y | net use * /delete")]
    [InlineData("unzip -p a.zip fisier.txt")]
    [InlineData("docker run -u %USERNAME% x")]
    [InlineData("$bypass = \"da\"; $compass = 'nord'")]
    [InlineData("ParameterBinding(New-LocalUser): name=\"Password\"; value=\"System.Security.SecureString\"")]
    [InlineData("Start-Process notepad -ArgumentList 'user ana cuvinte'")]
    [InlineData("net use Z: https://dav.lab/x /user:ana")]
    [InlineData("echo gata | find \"g\"")]
    [InlineData("tool -p \"$(Get-Secret lab)\"")]
    public void An_ordinary_word_stays_readable(string text) => Hides(text, text);

    [Theory]
    [InlineData("net user a ", "net use \\\\s\\d “& ")]
    [InlineData("", ";psexec -p “password:")]
    [InlineData("", "$p='apsexec -p 'a',")]
    [InlineData("", "tool -p='a b'")]
    [InlineData("cmd /c ", "net user a 'b & ")]
    [InlineData("", "Start-Process net -ArgumentList 'user ")]
    [InlineData("", "echo a ")]
    [InlineData("", "Command=net; Arguments=user a b")]
    [InlineData("", "smbclient -U “a%b ")]
    [InlineData("", ";reg add x /v password /d “a")]
    [InlineData("", "-p=“password;")]
    [InlineData("net user a \"", "$(")]
    [InlineData("", "netsh key ")]
    [InlineData("", "\"\"net user a “")]
    public void Sixty_four_thousand_characters_take_under_half_a_second(string start, string piece)
    {
        var text = start + string.Concat(Enumerable.Repeat(piece, 64_000 / piece.Length + 1));
        // the best of several runs: a busy machine can slow one down, but no run is faster than the work that it does
        TimeSpan limit = TimeSpan.FromMilliseconds(500), best = TimeSpan.MaxValue;
        for (int run = 0; run < 10 && best >= limit; run++)
        {
            var clock = WorkClock.StartNew();
            SecretMask.Apply(text);
            if (clock.Elapsed < best) best = clock.Elapsed;
        }
        Assert.True(best < limit, $"{best}");
    }

    /// <summary>A line written to be read again and again is not read to its end: its program is shown, its arguments are not, and the text says why.</summary>
    [Fact]
    public void Above_the_limit_only_the_program_is_shown_and_the_reason()
    {
        var arguments = string.Concat(Enumerable.Repeat("-p=“password;", 5000));
        Hides(@"C:\x\tool.exe " + arguments, @"C:\x\tool.exe " + SecretMask.NotChecked);
        Assert.Equal(SecretMask.NotChecked, SecretMask.Arguments(@"C:\x\tool.exe", arguments));
    }

    [Fact]
    public void The_notice_promises_no_more_than_what_is_done()
    {
        Assert.Contains("Parolele recunoscute în comenzi se ascund; una scrisă altfel poate rămâne vizibilă.", SecretMask.Notice);
        Assert.Contains(M, SecretMask.Notice);
    }
}
