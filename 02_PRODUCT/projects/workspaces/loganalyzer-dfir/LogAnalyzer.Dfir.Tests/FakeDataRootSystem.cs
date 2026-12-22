using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The Windows part of the data folder check for tests that run anywhere: owners and rights are data kept by path, everything else happens on a real folder. A test can look at, refuse
/// or interrupt every single change of the disk.
/// </summary>
internal sealed class FakeDataRootSystem(string root) : IDataRootSystem
{
    public const string Admins = "S-1-5-32-544", Users = "S-1-5-32-545", Guests = "S-1-5-32-546";
    public const int Full = 0x1F01FF, ReadExecute = 0x1200A9;

    /// <summary>Made by an account that is not trusted.</summary>
    public static readonly EntryFacts Planted = new(Guests, [(Guests, Full)]);
    /// <summary>What an item of an older version inherited from %ProgramData%: standard users read it and add files to a folder.</summary>
    public static readonly EntryFacts Inherited = new(Admins, [(Admins, Full), (Users, ReadExecute | 0x6)]);
    public static readonly EntryFacts Readable = new(Admins, [(Admins, Full), (Users, ReadExecute)]);
    public static readonly EntryFacts AdministratorsOnly = new(Admins, [(Admins, Full)]);

    private readonly Dictionary<string, EntryFacts> _facts = new();
    public List<DataRootChange> Applied { get; } = [];
    public Exception? ReadFails { get; set; }
    /// <summary>A path nobody can look at, and one that is deleted between the listing of its folder and the reading.</summary>
    public string? Unreadable { get; set; }
    public Exception UnreadableIs { get; set; } = new IOException("acces refuzat");
    public string? Gone { get; set; }
    /// <summary>A file another program holds open without sharing: its rights can be read, its content cannot.</summary>
    public string? Held { get; set; }
    /// <summary>The size Windows would report, by relative path.</summary>
    public Dictionary<string, long> Lengths { get; } = new();

    /// <summary>What was made and with which rights, and every change in its order.</summary>
    public List<(string Path, DataRootRights Rights)> Folders { get; } = [];
    public List<(string Path, DataRootRights Rights)> FileRights { get; } = [];
    public IEnumerable<string> Files => FileRights.Select(f => f.Path);
    public List<string> Log { get; } = [];

    /// <summary>Called before every change of the disk with its number (from 1) and a description; what it throws is what the change throws.</summary>
    public Action<int, string>? Before { get; set; }
    public int Changes { get; private set; }

    /// <summary>The tests name an item with „/”, as the check does; the disk gives „\” on Windows.</summary>
    private string Full_(string path) => path.Length == 0 ? root : Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
    private void Change(string what)
    {
        Changes++;
        Log.Add(what);
        Before?.Invoke(Changes, what);
    }

    public void Own(string path, EntryFacts facts) => _facts[Full_(path)] = facts;
    public void OwnFull(string fullPath, EntryFacts facts) => _facts[fullPath] = facts;
    public void Forget(string path) => _facts.Remove(Full_(path));
    public EntryFacts Of(string path) => Read(Full_(path));

    public void Privileged(Action work) => work();
    public string Resolve(string fullPath) => fullPath;

    public EntryFacts Read(string fullPath)
    {
        if (ReadFails is not null) throw ReadFails;
        if (fullPath == Unreadable) throw UnreadableIs;
        if (fullPath == Gone) throw new FileNotFoundException("nu mai există");
        var facts = _facts.GetValueOrDefault(fullPath, fullPath.StartsWith(Path.Combine(root, "auth"), StringComparison.Ordinal) ? AdministratorsOnly : Readable);
        if (!File.Exists(fullPath)) return facts;
        return facts with { Length = Lengths.TryGetValue(Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/'), out var length) ? length : new FileInfo(fullPath).Length };
    }

    public void CreateFolder(string fullPath, DataRootRights rights)
    {
        Change("folder nou " + fullPath);
        if (Path.Exists(fullPath)) throw new IOException("numele este deja folosit");
        Directory.CreateDirectory(fullPath);
        Folders.Add((fullPath, rights));
        if (rights == DataRootRights.AdministratorsOnly) _facts[fullPath] = AdministratorsOnly;
    }

    public void Apply(string rootPath, DataRootChange change)
    {
        Change("drepturi " + change.Path);
        Applied.Add(change);
        _facts.Remove(Full_(change.Path));
    }

    public FileStream OpenRead(string fullPath)
    {
        if (File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("a devenit o legătură");
        if (fullPath == Held) throw new IOException("este ținut deschis de un program");
        return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    public FileStream CreateFile(string fullPath, DataRootRights rights)
    {
        Change("fișier nou " + fullPath);
        FileRights.Add((fullPath, rights));
        var file = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        _open.Add(file);
        return file;
    }

    private readonly List<FileStream> _open = [];

    /// <summary>The process ends: whatever it held open is let go.</summary>
    public void ProcessEnds()
    {
        foreach (var file in _open) file.Dispose();
        _open.Clear();
    }

    public void Rename(string from, string to)
    {
        Change("redenumire " + from + " -> " + to);
        if (Path.Exists(to)) throw new IOException("numele este deja folosit");
        if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
        foreach (var key in _facts.Keys.Where(k => k == from || k.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList())
        {
            _facts[to + key[from.Length..]] = _facts[key];
            _facts.Remove(key);
        }
    }

    public void Delete(string fullPath)
    {
        Change("ștergere " + fullPath);
        var attributes = File.GetAttributes(fullPath);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) && !(OperatingSystem.IsWindows() && attributes.HasFlag(FileAttributes.Directory))) File.Delete(fullPath);
        else if (attributes.HasFlag(FileAttributes.Directory)) Directory.Delete(fullPath, recursive: false);
        else
        {
            using (new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }      // as Windows: not while somebody holds it open without sharing
            File.Delete(fullPath);
        }
        _facts.Remove(fullPath);
    }
}
