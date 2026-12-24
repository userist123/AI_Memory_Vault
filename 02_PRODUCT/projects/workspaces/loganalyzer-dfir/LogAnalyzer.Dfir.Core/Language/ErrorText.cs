using System.ComponentModel;
using System.Data.Common;
using System.Net.Sockets;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// An error in Romanian, for the screen and for a report. .NET writes its messages in English on every Windows ("Could not find a part of the path…"): the common
/// ones are said in Romanian here, by type and by the code Windows gave. What one of our own assemblies wrote is Romanian already and stays as it is. Anything
/// else is quoted in a Romanian frame, so nothing is lost and nothing is guessed.
/// </summary>
/// <remarks>
/// Made to stand where <c>ex.Message</c> stood: it begins with a small letter, because it follows a colon or a bracket, and it ends with a full stop, as .NET's
/// messages do (<c>.TrimEnd('.')</c> before a bracket or another full stop). Shown alone, it gets its capital from <c>UiSentence.Start</c>.
/// </remarks>
public static class ErrorText
{
    private const string Cancelled = "operația a fost anulată", TimedOut = "timpul de așteptare a trecut fără răspuns", NoMemory = "nu este destulă memorie liberă; închideți alte programe și încercați din nou",
        NoRights = "contul nu are drepturile necesare", WrongKey = "parola sau cheia nu este cea corectă, ori datele sunt deteriorate",
        NoServer = "adresa serverului nu a fost găsită; verificați legătura la rețea", ServerSilent = "serverul nu răspunde; verificați legătura la rețea";

    public static string Of(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var ex = Cause(error);
        if (ex is OperationCanceledException) return (ex.InnerException is TimeoutException ? TimedOut : Cancelled) + ".";
        if (IsOurText(ex)) return ex.Message;
        if (Known(ex) is { } said) return said + ".";
        var text = ex.Message.Trim().TrimEnd('.');
        return $"eroare de sistem („{(text.Length > 0 ? text : ex.GetType().Name)}”).";
    }

    /// <summary>The error inside a wrapper that says nothing of its own.</summary>
    private static Exception Cause(Exception ex)
    {
        while (true)
        {
            var inner = ex switch
            {
                OperationCanceledException => null,
                AggregateException many => many.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) ?? many.InnerException,
                TargetInvocationException or TypeInitializationException => ex.InnerException,
                { InnerException: { } same } when same.Message == ex.Message => same,
                _ => null,
            };
            if (inner is null) return ex;
            ex = inner;
        }
    }

    // ---------------------------------------------------------------- whose text it is

    /// <summary>A text written in one of our assemblies: neither the one .NET has for the type, nor the one Windows has for the code.</summary>
    private static bool IsOurText(Exception ex)
    {
        if (!IsOurs(ex.Source) && !IsOurs(ex.GetType().Assembly.GetName().Name) || string.IsNullOrWhiteSpace(ex.Message)) return false;
        if (Code(ex) is > 0 and var code && ex.Message == new Win32Exception(code).Message) return false;
        return DefaultText(ex.GetType()) is not { Length: > 0 } text || !ex.Message.StartsWith(text, StringComparison.Ordinal);
    }

    private static bool IsOurs(string? assembly) => assembly?.StartsWith("LogAnalyzer", StringComparison.Ordinal) == true;

    private static string? DefaultText(Type type)
    {
        try { return type.GetConstructor(Type.EmptyTypes)?.Invoke(null) is Exception plain ? plain.Message : null; }
        catch (TargetInvocationException) { return null; }
    }

    // ---------------------------------------------------------------- the known errors

    private static string? Known(Exception ex)
    {
        var path = InQuotes(ex.Message);
        switch (ex)
        {
            case RegexMatchTimeoutException: return "căutarea după expresia regulată a durat prea mult și a fost oprită";
            case TimeoutException: return TimedOut;
            case OutOfMemoryException: return NoMemory;
            case FileNotFoundException { FileName: { } part } when part.Contains(", Version=", StringComparison.Ordinal):
                return $"lipsește o componentă a aplicației („{part.Split(',')[0]}”); reinstalați aplicația";
            case FileNotFoundException missing: return ByCode(2, missing.FileName ?? path);
            case DriveNotFoundException: return ByCode(15, path);
            case SecurityException: return "accesul este refuzat: " + NoRights;
            case EndOfStreamException: return ByCode(38, path);
            // a method .NET does not read (99 is AES with a password) is not damage: a new copy of the same archive would fail the same way
            case InvalidDataException when ex.Message.Contains("compression method", StringComparison.Ordinal) || ex.Message.Contains("was compressed using", StringComparison.Ordinal):
                return "arhiva are parolă sau folosește o metodă de comprimare pe care aplicația nu o citește; dezarhivați-o cu programul cu care a fost făcută și faceți din nou arhiva ZIP, fără parolă";
            case InvalidDataException: return ReadFailure.Damaged;
            case JsonException json: return "textul JSON este deteriorat sau nu are forma așteptată" + AtLine(json.LineNumber + 1);
            case XmlException xml: return "textul XML este deteriorat sau nu are forma așteptată" + AtLine(xml.LineNumber);
            case YamlDotNet.Core.YamlException yaml: return "textul YAML nu este scris corect" + AtLine((long)yaml.Start.Line);
            case CryptographicException crypto: return Crypto(crypto);
            case DbException database: return Database(database);
            case SocketException socket: return Socket(socket.SocketErrorCode);
        }
        return ex.GetType().FullName == HttpError ? Http(ex) : ByCode(Code(ex), path);
    }

    /// <summary>The Windows error code an exception carries; 0 = none.</summary>
    private static int Code(Exception ex)
    {
        if (ex is Win32Exception windows) return windows.NativeErrorCode;
        if ((ex.HResult & 0xFFFF0000) == 0x80070000) return ex.HResult & 0xFFFF;
        // where the tests run outside Windows an IOException carries the number of that system
        return ex is IOException && !OperatingSystem.IsWindows() ? ex.HResult switch { 11 => 32, 17 => 80, 28 => 112, 30 => 19, 36 => 206, 39 => 145, _ => 0 } : 0;
    }

    private static string? ByCode(int code, string? path)
    {
        var named = path is { Length: > 0 } ? $" „{RoText.ReadablePath(path)}”" : "";
        var isKey = path?.StartsWith("HKEY_", StringComparison.Ordinal) == true;
        return code switch
        {
            2 => $"fișierul{named} nu există",
            3 => named.Length > 0 ? $"calea{named} nu există: lipsește un folder din ea sau discul nu este conectat" : "folderul nu există",
            5 when isKey => $"accesul la cheia de registru{named} este refuzat: {NoRights}",
            5 => named.Length > 0 ? $"accesul la{named} este refuzat: contul nu are drepturi, fișierul este protejat la scriere sau calea este a unui folder" : "accesul este refuzat: " + NoRights,
            8 or 14 or 1455 => NoMemory,
            13 => "datele sunt deteriorate sau nu au forma așteptată",
            15 => $"discul{named} nu există sau nu este conectat",
            19 => $"discul sau mediul este protejat la scriere{In(named)}",
            21 => $"dispozitivul nu este pregătit: nu are un mediu introdus sau nu este conectat{In(named)}",
            23 or 1117 or 1392 or 1393 => $"discul nu poate fi citit sau scris: este deteriorat ori s-a deconectat{In(named)}",
            32 or 33 => $"fișierul{named} este deschis în alt program sau în această aplicație; închideți-l și încercați din nou",
            38 => "datele se termină mai devreme decât trebuie: fișierul este trunchiat sau deteriorat",
            39 or 112 => $"nu mai este loc pe disc{In(named)}; eliberați spațiu și încercați din nou",
            51 or 53 or 54 or 55 or 59 or 64 or 67 or 121 or 1203 or 1222 or 1231 or 1232 =>
                $"calea de rețea{named} nu răspunde: calculatorul este oprit sau deconectat, ori partajarea nu mai există",
            80 or 183 => $"fișierul sau folderul{named} există deja",
            86 or 1326 => "numele contului sau parola nu este corectă",
            123 or 161 => $"calea{named} nu este scrisă corect sau are semne care nu sunt permise",
            145 => $"folderul{named} nu este gol",
            206 => $"calea{named} este prea lungă; alegeți un folder cu o cale mai scurtă",
            225 or 226 => $"antivirusul a blocat fișierul{named}",
            433 or 1167 => $"dispozitivul s-a deconectat{In(named)}",
            740 or 1314 => "este nevoie de drepturi de administrator",
            995 or 1223 => Cancelled,
            1460 => TimedOut,
            1722 => "calculatorul sau serviciul Windows cerut nu răspunde",
            _ => null,
        };
    }

    private static string In(string named) => named.Length > 0 ? $" ({named.TrimStart()})" : "";

    private static string AtLine(long? line) => line > 0 ? $", la linia {line}" : "";

    private static string? Crypto(CryptographicException ex) => unchecked((uint)ex.HResult) switch
    {
        _ when ex is AuthenticationTagMismatchException || ex.Message.StartsWith("Padding is invalid", StringComparison.Ordinal) => WrongKey,
        0x80070056 => WrongKey,                                                                          // the password of a certificate file
        0x8009000B or 0x8009000D or 0x80090016 => "cheia nu este disponibilă pentru acest cont sau pe acest calculator",
        0x8010006E or 0x80090036 => Cancelled,
        0x8010006B => "codul PIN al cardului nu este corect",
        0x8010006C => "cardul este blocat după prea multe coduri PIN greșite",
        0x8010000C or 0x80100069 => "cardul nu este în cititor",
        0x8010002E or 0x8010001D => "nu este conectat niciun cititor de carduri",
        _ => ByCode(Code(ex), null),
    };

    /// <summary>The meaning the working database gives to the same codes (<c>DatabaseService.WhyUnreadable</c>), for any SQLite file. This assembly does not know the type, only its base.</summary>
    private static string? Database(DbException ex) => ex.GetType().GetProperty("SqliteErrorCode")?.GetValue(ex) switch
    {
        5 or 6 => "baza de date este folosită de alt program; încercați din nou",
        7 => NoMemory,
        8 => "baza de date poate fi numai citită: fișierul sau discul este protejat la scriere",
        9 => "operația a fost oprită",   // also our own time limit, not only a person's cancel
        10 => "baza de date nu poate fi citită sau scrisă: discul este deteriorat ori s-a deconectat",
        11 => "fișierul bazei de date este deteriorat",
        13 => ByCode(112, null),
        14 => "baza de date nu poate fi deschisă: fișierul lipsește sau accesul este refuzat",
        26 => "fișierul bazei de date este deteriorat sau a fost scris cu altă cheie",
        _ => null,
    };

    /// <summary>Known by its name only: this assembly is also in the isolated edition, which must not hold a reference to the network library.</summary>
    private const string HttpError = "System.Net.Http.HttpRequestException";

    private static string? Http(Exception ex)
    {
        object? Said(string property) => ex.GetType().GetProperty(property)?.GetValue(ex);
        if (Said("StatusCode") is Enum status) return $"serverul a răspuns cu eroarea {Convert.ToInt32(status, System.Globalization.CultureInfo.InvariantCulture)}";
        return Said("HttpRequestError")?.ToString() switch
        {
            "NameResolutionError" => NoServer,
            "ConnectionError" => ServerSilent,
            "SecureConnectionError" => "legătura securizată cu serverul nu s-a putut face: certificatul lui nu este acceptat sau protocolul nu se potrivește",
            _ => ex.InnerException is SocketException socket ? Socket(socket.SocketErrorCode) : null,
        };
    }

    private static string? Socket(SocketError error) => error switch
    {
        SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => NoServer,
        SocketError.ConnectionRefused or SocketError.TimedOut or SocketError.HostDown or SocketError.HostUnreachable or SocketError.NetworkDown or SocketError.NetworkUnreachable => ServerSilent,
        SocketError.ConnectionReset or SocketError.ConnectionAborted => "legătura cu celălalt calculator s-a întrerupt",
        _ => null,
    };

    /// <summary>The path (or key, or drive) .NET puts between apostrophes in its message.</summary>
    private static string? InQuotes(string message) => Regex.Match(message, @"(?<=^|[\s:])'(?<what>(?:(?!' with working directory ').)+)'", RegexOptions.Singleline) is { Success: true } m ? m.Groups["what"].Value : null;
}
