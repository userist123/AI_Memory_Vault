using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Language;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The messages of .NET are English on every Windows. The errors here are real ones, thrown by .NET and by SQLite; the codes only Windows gives are put on an
/// exception that .NET could have thrown (<see cref="ByWindows"/>).
/// </summary>
public sealed class ErrorTextTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la_error_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);

    private static string Said(Action fails)
    {
        var ex = Record.Exception(fails);
        Assert.NotNull(ex);
        var said = ErrorText.Of(ex!);
        // no English left, a small letter first (it follows a colon) and one full stop at the end
        Assert.DoesNotMatch("(?i)\\b(the|could|not|find|file|path|access|denied|is|was|error|data)\\b", Regex.Replace(said, "„[^”]*”", ""));
        Assert.True(char.IsLower(said[0]), said);
        Assert.Matches(@"[^.]\.$", said);
        return said;
    }

    private static Exception ByWindows(uint hresult, string message, Func<string, int, Exception>? make = null)
    {
        var ex = (make ?? ((m, h) => new IOException(m, h)))(message, unchecked((int)hresult));
        ex.HResult = unchecked((int)hresult);
        ex.Source = "System.Private.CoreLib";
        return ex;
    }

    [Fact]
    public void A_missing_file_and_a_missing_folder_are_named()
    {
        Assert.Equal($"fișierul „{At("nu.txt")}” nu există.", Said(() => File.ReadAllText(At("nu.txt"))));
        Assert.Equal($"calea „{At("lipsă", "nu.txt")}” nu există: lipsește un folder din ea sau discul nu este conectat.", Said(() => File.ReadAllText(At("lipsă", "nu.txt"))));
    }

    [Fact]
    public void A_refused_access_says_what_can_be_the_cause()
    {
        // a folder read as a file: refused on every system, also for an administrator
        Assert.Equal($"accesul la „{_dir}” este refuzat: contul nu are drepturi, fișierul este protejat la scriere sau calea este a unui folder.", Said(() => File.ReadAllText(_dir)));
        Assert.Equal("accesul la cheia de registru „HKEY_LOCAL_MACHINE\\SECURITY” este refuzat: contul nu are drepturile necesare.",
            ErrorText.Of(ByWindows(0x80070005, "Access to the registry key 'HKEY_LOCAL_MACHINE\\SECURITY' is denied.", (m, _) => new UnauthorizedAccessException(m))));
        Assert.Equal("accesul este refuzat: contul nu are drepturile necesare.", ErrorText.Of(ByWindows(0x80070005, "Access is denied.", (m, h) => new System.Runtime.InteropServices.COMException(m, h))));
    }

    [Fact]
    public void A_file_held_by_a_program_a_file_that_exists_and_a_name_too_long()
    {
        var path = At("ținut.txt");
        using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal($"fișierul „{path}” este deschis în alt program sau în această aplicație; închideți-l și încercați din nou.", Said(() => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose()));
        Assert.Equal($"fișierul sau folderul „{path}” există deja.", Said(() => new FileStream(path, FileMode.CreateNew).Dispose()));
        Assert.Contains("prea lung", Said(() => throw ByWindows(0x800700CE, "The specified file name or path is too long.", (m, _) => new PathTooLongException(m))));
    }

    [Theory]
    [InlineData(0x80070070, "There is not enough space on the disk. : 'D:\\caz\\a.bin'", "nu mai este loc pe disc („D:\\caz\\a.bin”); eliberați spațiu și încercați din nou.")]
    [InlineData(0x80070020, "The process cannot access the file because it is being used by another process.", "fișierul este deschis în alt program sau în această aplicație; închideți-l și încercați din nou.")]
    [InlineData(0x80070035, "The network path was not found. : '\\\\srv\\probe'", "calea de rețea „\\\\srv\\probe” nu răspunde: calculatorul este oprit sau deconectat, ori partajarea nu mai există.")]
    [InlineData(0x80070040, "The specified network name is no longer available.", "calea de rețea nu răspunde: calculatorul este oprit sau deconectat, ori partajarea nu mai există.")]
    [InlineData(0x80070013, "The media is write protected. : 'E:\\'", "discul sau mediul este protejat la scriere („E:\\”).")]
    [InlineData(0x80070015, "The device is not ready. : 'E:\\'", "dispozitivul nu este pregătit: nu are un mediu introdus sau nu este conectat („E:\\”).")]
    [InlineData(0x8007045D, "The request could not be performed because of an I/O device error.", "discul nu poate fi citit sau scris: este deteriorat ori s-a deconectat.")]
    [InlineData(0x800700E1, "Operation did not complete successfully because the file contains a virus. : 'C:\\p.exe'", "antivirusul a blocat fișierul „C:\\p.exe”.")]
    [InlineData(0x80070003, "Could not find the drive 'Z:\\'. The drive might not be ready or might not be mapped.", "calea „Z:\\” nu există: lipsește un folder din ea sau discul nu este conectat.")]
    public void The_codes_of_windows(uint hresult, string message, string said) => Assert.Equal(said, ErrorText.Of(ByWindows(hresult, message)));

    [Fact]
    public void A_full_disk_of_this_system()
    {
        if (!File.Exists("/dev/full")) return;   // Linux only; the Windows code is above
        Assert.Contains("nu mai este loc pe disc", Said(() => { using var full = new FileStream("/dev/full", FileMode.Open, FileAccess.Write); full.WriteByte(1); full.Flush(); }));
    }

    [Fact]
    public void Damaged_json_xml_and_yaml_are_said_with_their_line()
    {
        Assert.Equal("textul JSON este deteriorat sau nu are forma așteptată, la linia 3.", Said(() => JsonDocument.Parse("{\n \"a\": 1,\n \"b\" }")));
        Assert.Equal("textul JSON este deteriorat sau nu are forma așteptată, la linia 1.", Said(() => JsonSerializer.Deserialize<int[]>("[\"x\"]")));
        Assert.Equal("textul XML este deteriorat sau nu are forma așteptată, la linia 2.", Said(() => XDocument.Parse("<a>\n<b></a>")));
        Assert.StartsWith("textul YAML nu este scris corect, la linia ", Said(() => new YamlDotNet.Serialization.Deserializer().Deserialize<object>("a: [1, 2\nb: 3")));
        Assert.Equal("fișierul este deteriorat sau nu are formatul așteptat.", Said(() => { using var zip = new System.IO.Compression.ZipArchive(new MemoryStream([1, 2, 3]), System.IO.Compression.ZipArchiveMode.Read); }));
        Assert.StartsWith("datele se termină mai devreme", Said(() => new BinaryReader(new MemoryStream([1])).ReadInt64()));
    }

    [Fact]
    public void A_wrong_password_or_key_is_not_told_apart_from_damaged_data()
    {
        const string wrong = "parola sau cheia nu este cea corectă, ori datele sunt deteriorate.";
        Assert.Equal(wrong, Said(() => { using var gcm = new AesGcm(new byte[32], 16); gcm.Decrypt(new byte[12], new byte[4], new byte[16], new byte[4]); }));
        Assert.Equal(wrong, Said(() => { using var aes = Aes.Create(); aes.Key = new byte[32]; aes.DecryptCbc(new byte[16], new byte[16]); }));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var made = new CertificateRequest("CN=proba", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var pfx = made.Export(X509ContentType.Pkcs12, "buna");
        Assert.Equal(wrong, Said(() => X509CertificateLoader.LoadPkcs12(pfx, "alta")));
        Assert.Equal("cheia nu este disponibilă pentru acest cont sau pe acest calculator.", ErrorText.Of(ByWindows(0x8009000B, "Key not valid for use in specified state.", (m, _) => new CryptographicException(m))));
    }

    [Fact]
    public void The_errors_of_sqlite()
    {
        SQLitePCL.Batteries_V2.Init();
        void Query(string file, string sql)
        {
            using var c = new SqliteConnection($"Data Source={file};Mode=ReadWrite;Pooling=False");
            c.Open();
            using var command = c.CreateCommand();
            command.CommandText = sql;
            command.ExecuteScalar();
        }
        File.WriteAllText(At("altceva.db"), new string('x', 5000));
        Assert.Equal("fișierul bazei de date este deteriorat sau a fost scris cu altă cheie.", Said(() => Query(At("altceva.db"), "SELECT count(*) FROM sqlite_master")));
        Assert.Equal("baza de date nu poate fi deschisă: fișierul lipsește sau accesul este refuzat.", Said(() => Query(At("lipsă.db"), "SELECT 1")));
        Assert.Equal("fișierul bazei de date este deteriorat.", ErrorText.Of(new SqliteException("database disk image is malformed", 11)));
        Assert.StartsWith("nu mai este loc pe disc;", ErrorText.Of(new SqliteException("database or disk is full", 13)));
        Assert.StartsWith("baza de date este folosită de alt program", ErrorText.Of(new SqliteException("database is locked", 5)));
        File.WriteAllBytes(At("goală.db"), []);
        Assert.StartsWith("eroare de sistem („SQLite Error 1: ", Said(() => Query(At("goală.db"), "SELECT * FROM lipsa")));
    }

    [Fact]
    public async Task Cancelled_out_of_time_and_out_of_memory()
    {
        Assert.Equal("operația a fost anulată.", Said(() => new CancellationToken(true).ThrowIfCancellationRequested()));
        Assert.Equal("operația a fost anulată.", ErrorText.Of(await Record.ExceptionAsync(() => Task.Delay(1000, new CancellationToken(true)))));
        Assert.Equal("timpul de așteptare a trecut fără răspuns.", ErrorText.Of(await Record.ExceptionAsync(() => new TaskCompletionSource().Task.WaitAsync(TimeSpan.FromMilliseconds(1)))));
        Assert.Equal("timpul de așteptare a trecut fără răspuns.", ErrorText.Of(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 1 seconds elapsing.", new TimeoutException())));
        Assert.StartsWith("nu este destulă memorie", ErrorText.Of(new OutOfMemoryException()));
        Assert.StartsWith("căutarea după expresia regulată", Said(() => Regex.IsMatch(new string('a', 40) + "!", "^(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(5))));
    }

    [Fact]
    public void The_network()
    {
        Assert.StartsWith("serverul nu răspunde", ErrorText.Of(new SocketException((int)SocketError.ConnectionRefused)));
        Assert.StartsWith("adresa serverului nu a fost găsită", ErrorText.Of(new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.")));
        Assert.Equal("serverul a răspuns cu eroarea 503.", ErrorText.Of(new HttpRequestException("Response status code does not indicate success: 503.", null, System.Net.HttpStatusCode.ServiceUnavailable)));
    }

    /// <summary>An assembly of ours writes its own sentence; it is thrown from here, and the name of this assembly begins like the others.</summary>
    [Fact]
    public void What_our_assemblies_say_stays_as_it_is()
    {
        static string Thrown(Exception ex) => ErrorText.Of(Record.Exception((Action)(() => throw ex))!);
        Assert.Equal("Fișierul X nu are antet", Thrown(new FormatException("Fișierul X nu are antet")));
        Assert.Equal("nu mai este loc pe discul bazei", Thrown(new IOException("nu mai este loc pe discul bazei", unchecked((int)0x80070070))));
        // … but not the text .NET or Windows would have written there
        Assert.Equal("eroare de sistem („Specified method is not supported”).", Thrown(new NotSupportedException()));
        Assert.Equal("accesul este refuzat: contul nu are drepturile necesare.", Thrown(new Win32Exception(5)));
        Assert.Equal("accesul este refuzat: contul nu are drepturile necesare.", Thrown(new UnauthorizedAccessException(new Win32Exception(5).Message)));
    }

    [Fact]
    public void A_wrapper_gives_way_to_its_cause_and_the_unknown_is_quoted()
    {
        var cause = Record.Exception(() => File.ReadAllText(At("nu.txt")))!;
        var named = $"fișierul „{At("nu.txt")}” nu există.";
        Assert.Equal(named, ErrorText.Of(new AggregateException(new OperationCanceledException(), cause)));
        Assert.Equal(named, ErrorText.Of(new System.Reflection.TargetInvocationException(cause)));
        Assert.Equal(named, ErrorText.Of(Record.Exception((Action)(() => throw new InvalidOperationException(cause.Message, cause)))!));
        Assert.Equal("eroare de sistem („Sequence contains no elements”).", Said(() => Array.Empty<int>().First()));
        Assert.Equal("eroare de sistem („Input string was not in a correct format”).", ErrorText.Of(ByWindows(0x80131537, "Input string was not in a correct format.", (m, _) => new FormatException(m))));
    }

    /// <summary>The windows of this area no longer show the message of .NET.</summary>
    [Theory]
    [InlineData("ActivationWindow")]
    [InlineData("AboutWindow")]
    [InlineData("MediaCenterView")]
    public void The_windows_show_the_romanian_text(string view)
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", view + ".xaml.cs"));
        Assert.Contains("ErrorText.Of(ex)", code);
        Assert.DoesNotContain(": \" + ex.Message", code);
    }
}

public sealed class ErrorTextWave14Tests
{
    [Theory]
    [InlineData("An error occurred trying to start process 'C:\\Unelte\\nu-exista.exe' with working directory 'C:\\Caz'. The system cannot find the file specified.")]
    [InlineData("An error occurred trying to start process '/tmp/nu-exista.exe' with working directory '/tmp'. No such file or directory")]
    public void Only_the_first_of_two_quoted_paths_is_named(string message)
    {
        var ex = new Win32Exception(2, message) { Source = "System.Diagnostics.Process" };
        var path = message.Split('\'')[1];
        Assert.Equal($"fișierul „{path}” nu există.", ErrorText.Of(ex));
    }

    [Fact]
    public void An_apostrophe_inside_a_path_is_kept() =>
        Assert.Contains("the kids' photos", ErrorText.Of(new FileNotFoundException("Could not find file 'D:\\the kids' photos\\a.txt'.") { Source = "System.Private.CoreLib" }));

    /// <summary>A real archive whose entry says method 99 (AES with a password), as .NET itself refuses it.</summary>
    [Theory]
    [InlineData(99)]
    [InlineData(12)]
    public void A_zip_with_a_method_dotnet_does_not_read_is_not_called_damaged(int method)
    {
        var made = new MemoryStream();
        using (var zip = new ZipArchive(made, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("a.txt", CompressionLevel.Optimal).Open())
            entry.Write("abcabcabcabc"u8);
        var bytes = made.ToArray();
        bytes[8] = (byte)method;                                                   // local header
        var central = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
        bytes[central + 10] = (byte)method;
        var ex = Record.Exception(() =>
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            using var entry = zip.Entries[0].Open();
            entry.CopyTo(Stream.Null);
        });
        Assert.NotNull(ex);
        Assert.StartsWith("arhiva are parolă sau folosește o metodă de comprimare", ErrorText.Of(ex!));
    }

    [Fact]
    public void An_interrupted_sqlite_statement_was_stopped_not_cancelled() =>
        Assert.Equal("operația a fost oprită.", ErrorText.Of(new SqliteException("interrupted", 9)));
}
