namespace LogAnalyzer.Dfir.Windows.Acquisition;

public enum SourceState { There, NotThere, Refused }

/// <summary><c>Directory.Exists</c> is also false when access is refused; this keeps the two apart.</summary>
public static class SourceProbe
{
    public static SourceState Folder(string path, Func<string, FileAttributes>? attributes = null)
    {
        try { return (attributes ?? File.GetAttributes)(path).HasFlag(FileAttributes.Directory) ? SourceState.There : SourceState.NotThere; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return SourceState.NotThere; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return SourceState.Refused; }
    }
}
