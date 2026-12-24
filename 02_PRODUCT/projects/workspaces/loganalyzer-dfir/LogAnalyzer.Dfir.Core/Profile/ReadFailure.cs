namespace LogAnalyzer.Dfir.Profile;

/// <summary>Why a file the application depends on could not be read, in words for the screen and the report.</summary>
public static class ReadFailure
{
    public const string Damaged = "fișierul este deteriorat sau nu are formatul așteptat";

    public static string Reason(Exception ex)
    {
        if (ex is UnauthorizedAccessException) return "accesul la fișier este refuzat";
        int code = ex.HResult & 0xFFFF;
        // Windows: sharing / lock violation. Elsewhere (tests): the advisory lock answers EWOULDBLOCK.
        if (code is 32 or 33 || (!OperatingSystem.IsWindows() && code == 11)) return "fișierul este ținut deschis de alt program";
        return "fișierul nu poate fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
    }
}
