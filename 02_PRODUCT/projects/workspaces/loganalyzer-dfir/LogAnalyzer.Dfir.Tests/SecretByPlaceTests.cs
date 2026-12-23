using System;
using System.Diagnostics;
using System.Linq;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review r15a, 5: programs that take the password by its place among the words. Only the value is hidden, the command stays readable, and an ordinary command or a sentence that looks like
/// one keeps every word. Every command line here is invented.
/// </summary>
public sealed class SecretByPlaceTests
{
    private const string M = "•••";

    /// <summary>Also a second time: a text passes the mask again in the outputs, and must not change any more.</summary>
    private static void Hides(string input, string expected)
    {
        Assert.Equal(expected, SecretMask.Apply(input));
        Assert.Equal(expected, SecretMask.Apply(expected));
    }

    [Theory]
    // Sysinternals Autologon
    [InlineData("autologon.exe ana LAB Parola1", "autologon.exe ana LAB " + M)]
    [InlineData("\"C:\\Tools\\Autologon64.exe\" ana LAB \"Parola mea 1\"", "\"C:\\Tools\\Autologon64.exe\" ana LAB " + M)]
    [InlineData("autologon.exe /accepteula ana LAB Parola1", "autologon.exe /accepteula ana LAB " + M)]
    [InlineData("autologon64 ana . Parola1 /accepteula", "autologon64 ana . " + M + " /accepteula")]
    [InlineData("cmd /c autologon.exe ana LAB Parola1&whoami", "cmd /c autologon.exe ana LAB " + M + "&whoami")]
    [InlineData("cmd /c \"autologon.exe ana LAB Parola1\"", "cmd /c \"autologon.exe ana LAB " + M + "\"")]
    [InlineData("cmd /c autologon.exe ana LAB 'x & C:\\Users\\Public\\evil.exe & rem '", "cmd /c autologon.exe ana LAB " + M + " & C:\\Users\\Public\\evil.exe & rem '")]
    // Oracle
    [InlineData("sqlplus ana/Parola1@orcl", "sqlplus ana/" + M + "@orcl")]
    [InlineData("sqlplus -S -L ana/Parola1@//10.0.0.5:1521/orcl @C:\\x\\raport.sql", "sqlplus -S -L ana/" + M + "@//10.0.0.5:1521/orcl @C:\\x\\raport.sql")]
    [InlineData("C:\\oracle\\bin\\sqlplus.exe ana/\"P@rola 1\"@orcl", "C:\\oracle\\bin\\sqlplus.exe ana/" + M + "@orcl")]
    [InlineData("sqlplus \"sys/Parola1@orcl as sysdba\"", "sqlplus \"sys/" + M + "@orcl as sysdba\"")]
    [InlineData("sqlplus ana/Parola1", "sqlplus ana/" + M)]
    [InlineData("expdp ana/Parola1@orcl schemas=HR dumpfile=a.dmp", "expdp ana/" + M + "@orcl schemas=HR dumpfile=a.dmp")]
    [InlineData("sqlldr control=a/b.ctl userid=ana/Parola1 log=a/b.log", "sqlldr control=a/b.ctl userid=ana/" + M + " log=a/b.log")]
    // VNC
    [InlineData("vncpasswd Parola1", "vncpasswd " + M)]
    [InlineData("\"C:\\Program Files\\VNC\\vncpasswd.exe\" Parola1", "\"C:\\Program Files\\VNC\\vncpasswd.exe\" " + M)]
    // rclone
    [InlineData("rclone obscure Parola1", "rclone obscure " + M)]
    [InlineData("rclone.exe --config C:\\x\\r.conf obscure 'Parola mea'", "rclone.exe --config C:\\x\\r.conf obscure " + M)]
    [InlineData("rclone config create arhiva sftp host 10.0.0.5 user ana pass Parola1", "rclone config create arhiva sftp host 10.0.0.5 user ana pass " + M)]
    [InlineData("rclone config update arhiva pass=Parola1 --all", "rclone config update arhiva pass=" + M + " --all")]
    // bitsadmin
    [InlineData("bitsadmin /setcredentials descarcare SERVER BASIC LAB\\ana Parola1", "bitsadmin /setcredentials descarcare SERVER BASIC LAB\\ana " + M)]
    [InlineData("bitsadmin.exe /rawreturn /SetCredentials \"o descarcare\" proxy ntlm ana \"Parola 1\"", "bitsadmin.exe /rawreturn /SetCredentials \"o descarcare\" proxy ntlm ana " + M)]
    // openssl
    [InlineData("openssl enc -aes-256-cbc -k Parola1 -in a.zip -out a.enc", "openssl enc -aes-256-cbc -k " + M + " -in a.zip -out a.enc")]
    [InlineData("openssl.exe aes-256-cbc -in a.zip -out a.enc -k \"Parola mea\"", "openssl.exe aes-256-cbc -in a.zip -out a.enc -k " + M)]
    [InlineData("openssl enc -aes-256-cbc -pass pass:Parola1 -in a.zip", "openssl enc -aes-256-cbc -pass " + M + " -in a.zip")]
    [InlineData("openssl pkcs12 -in a.pfx -passin pass:Parola1 -passout pass:Parola2 -nodes", "openssl pkcs12 -in a.pfx -passin " + M + " -passout " + M + " -nodes")]
    public void The_password_is_hidden_and_the_command_stays(string input, string expected) => Hides(input, expected);

    /// <summary>The program and its arguments are two fields of a task, a shortcut or a jump list.</summary>
    [Theory]
    [InlineData("C:\\Tools\\Autologon64.exe", "ana LAB Parola1", "ana LAB " + M)]
    [InlineData("sqlplus.exe", "-S ana/Parola1@orcl", "-S ana/" + M + "@orcl")]
    [InlineData("openssl", "enc -k Parola1 -in a", "enc -k " + M + " -in a")]
    public void The_arguments_kept_apart_are_read_with_their_program(string program, string arguments, string expected) => Assert.Equal(expected, SecretMask.Arguments(program, arguments));

    /// <summary>The quote of a task or a shortcut writes the program and its arguments as two fields; so does the XML of a task.</summary>
    [Theory]
    [InlineData("Command=C:\\oracle\\bin\\sqlplus.exe; UserId=SYSTEM; Arguments=-S ana/Parola1@orcl @C:\\x\\copie.sql", "Command=C:\\oracle\\bin\\sqlplus.exe; UserId=SYSTEM; Arguments=-S ana/" + M + "@orcl @C:\\x\\copie.sql")]
    [InlineData("<Command>\"C:\\Tools\\openssl.exe\"</Command><Arguments>enc -aes-256-cbc -k Parola1 -in a.zip</Arguments>", "<Command>\"C:\\Tools\\openssl.exe\"</Command><Arguments>enc -aes-256-cbc -k " + M + " -in a.zip</Arguments>")]
    [InlineData("Command=C:\\x\\alt.exe; Arguments=enc -k Parola1x -in a.zip", "Command=C:\\x\\alt.exe; Arguments=enc -k Parola1x -in a.zip")]
    public void The_two_fields_of_a_task_are_read_together(string input, string expected) => Hides(input, expected);

    /// <summary>Ordinary commands and sentences that look like the ones above: nothing in them is a password.</summary>
    [Theory]
    [InlineData("autologon.exe /accepteula")]
    [InlineData("autologon.exe a fost pornit din folderul Descărcări")]
    [InlineData("Programul Autologon64.exe a rulat de 3 ori pe stația LAB-PC")]
    [InlineData("Autologon activ, parolă salvată în registru")]
    [InlineData("autologon.exe ana LAB")]
    [InlineData("sqlplus / as sysdba")]
    [InlineData("sqlplus -S /nolog @C:/scripturi/raport.sql")]
    [InlineData("sqlplus ana@orcl @scripturi/raport.sql")]
    [InlineData("sqlplus -S ana@orcl < date/intrare.sql")]
    [InlineData("sqlplus și/sau expdp apar în jurnal")]
    [InlineData("expdp ana@orcl parfile=a/b.par logfile=a/b.log")]
    [InlineData("vncpasswd ~/.vnc/passwd")]
    [InlineData("vncpasswd /etc/vnc/passwd")]
    [InlineData("vncpasswd -f")]
    [InlineData("vncpasswd C:\\vnc\\parole.dat")]
    [InlineData("vncpasswd.exe a fost găsit pe stație")]
    [InlineData("rclone obscure -")]
    [InlineData("rclone copy C:\\date arhiva:pass --transfers 4")]
    [InlineData("rclone config show arhiva")]
    [InlineData("rclone sync D:\\pass arhiva:x")]
    [InlineData("bitsadmin /transfer descarcare /download /priority normal http://10.0.0.5/a.exe C:\\x\\a.exe")]
    [InlineData("bitsadmin /setproxysettings descarcare OVERRIDE 10.0.0.5:8080 \"<local>\"")]
    [InlineData("bitsadmin /removecredentials descarcare SERVER BASIC")]
    [InlineData("openssl x509 -in a.crt -text -noout")]
    [InlineData("openssl enc -aes-256-cbc -kfile C:\\x\\cheie.txt -in a.zip")]
    [InlineData("openssl s_client -connect 10.0.0.5:443 -key a.pem")]
    [InlineData("openssl req -new -newkey rsa:2048 -nodes -keyout a.key -out a.csr")]
    [InlineData("tar -k fisier.tar")]
    public void Ordinary_commands_and_sentences_stay_whole(string text) => Hides(text, text);

    [Fact]
    public void A_long_hostile_text_is_read_in_time()
    {
        foreach (var piece in new[] { "autologon.exe a ", "sqlplus -S ", "rclone config ", "openssl -", "bitsadmin /setcredentials ", "vncpasswd \"", "expdp userid=" })
        {
            var text = string.Concat(Enumerable.Repeat(piece, 200_000 / piece.Length));
            var watch = WorkClock.StartNew();
            SecretMask.Apply(text);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), piece + watch.Elapsed);
        }
    }
}
