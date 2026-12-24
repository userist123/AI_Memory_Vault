using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using RegistruTransferuri.Data;

namespace RegistruTransferuri.Services;

/// <summary>
/// Copie de rezerva a bazei deschise, facuta cu mecanismul SQLite, cu rotatie (ultimele 30 de versiuni).
/// Nu se copiaza fisierul: baza lucreaza in modul WAL, iar ultimele inregistrari stau in fisierul "-wal",
/// deci File.Copy le pierde fara nicio eroare.
/// Copia NU este criptata, ca si baza: DatabaseContext o deschide fara cheie. Cand baza va primi cheie, aceeasi cheie
/// trebuie data si copiei in CopyDatabase.
/// Fiecare copie primeste un manifest SHA-256 pentru verificarea integritatii la restaurare.
/// </summary>
public sealed class BackupService
{
    private const int MaxBackups = 30;

    public string CreateBackup(DatabaseContext db, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
        var backupPath = Path.Combine(backupDir, $"transferuri-{stamp}.db.bak");
        var partial = backupPath + ".partial";
        try
        {
            CopyDatabase(db.RawConnection, partial);
            File.Move(partial, backupPath, overwrite: false);
        }
        finally
        {
            File.Delete(partial);
        }

        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(backupPath)));
        File.WriteAllText(backupPath + ".sha256", hash);

        RotateBackups(backupDir);
        return backupPath;
    }

    private static void CopyDatabase(SqliteConnection source, string path)
    {
        var target = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        using var copy = new SqliteConnection(target.ConnectionString);
        copy.Open();
        source.BackupDatabase(copy);

        using var cmd = copy.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode = DELETE;"; // copia ramane un singur fisier
        cmd.ExecuteNonQuery();
        cmd.CommandText = "PRAGMA integrity_check;";
        if (cmd.ExecuteScalar() as string != "ok")
            throw new InvalidDataException("Copia de rezerva nu a trecut verificarea de integritate.");
    }

    public bool VerifyBackup(string backupPath)
    {
        var manifestPath = backupPath + ".sha256";
        if (!File.Exists(manifestPath)) return false;
        var expected = File.ReadAllText(manifestPath).Trim();
        var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(backupPath)));
        return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
    }

    private static void RotateBackups(string backupDir)
    {
        var backups = Directory.GetFiles(backupDir, "transferuri-*.db.bak")
            .OrderByDescending(f => f).Skip(MaxBackups).ToList();
        foreach (var old in backups)
        {
            File.Delete(old);
            var manifest = old + ".sha256";
            if (File.Exists(manifest)) File.Delete(manifest);
        }
    }
}
