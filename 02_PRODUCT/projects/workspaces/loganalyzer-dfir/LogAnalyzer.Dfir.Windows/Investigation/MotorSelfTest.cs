using System.IO.Compression;
using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Windows.Parsers;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The step of the self-test that runs the engine: starts it as the application does, on a synthetic log of three events, and compares every value with what
/// was written there. Without the engine, or on a station that does not let it start, the application works with the Windows reader: the step then says that
/// and is no failure. An engine that is missing from the folder, is another file, stops or gives another value is one.
/// </summary>
internal static class MotorSelfTest
{
    /// <summary>The log: raw deflate, Base64. Written by EvtxTestLog of the test project (MotorSelfTestTests makes it again and compares).</summary>
    private const string Log =
        "7dnLa1xlGMfx58ycmUzSdtKIwXqphqIpLeSmVmpbiyGXVltDsUFEFxKSiWmdZCST1MSgDRVRXEgpKC61IoK4caGo1D9BXam4deOuoCi40I6/51w6JxdFpdLN9zO8PfOe88x7f99pkpHq9OipasXWC5" +
        "PrqlJgebPtgV1rTx1eOWsAAAAAAOB/N1KdHpqZe8bSn+7zyXV93n8PsKNk9pbS7wNX3rsWdZ878smebP5Swexs0eyCrj+Ga2Pf1/0H8v++jpvCv3/+eDG+3laIrw9uEr+qeiub3P8tF19vWdeuy5n8" +
        "0aTcRxS7TXV9Fl6fee7ObX5/716zVwvN+X7l22/+qO/8PmgPAtsaPHF8cCD9pL/3AVpNFsgX6olHDTYaH4VxB93nWws2YmesYnO24AUqFU8nDy+1F2zJZq2qh3XlC8E+m1HYgj1rB6xPr7pN6k5FMR" +
        "N636vrKd2Zt5pyNZtWZK/yNd3vs+f0bE7Xu61fr3v1rt/269/K1erra3K5oNHwuUznrTZetJO2rKiFqEaznDrzZWZGf1op2Ymo9jOqa0pR87r7gdJouhiPvRHamBo7a5WoQzfacYU/bYOqckIdXbbn" +
        "o4/16M6iKqpFlXmVxdWkiD2doR3RQ6/Bi+i2FbvHBtQjT5O2TwX1RH30V4/upe/2X33Xv+lrwF6wvHq9K7Mqf51oyUzQQzbs/S5rksIkMN0yO1pb7LGo7XU1raZwDwws9MDbM3tl6quCOh2PczUKys" +
        "VBd1pz45z+umTHFLCsaaupzKloAeTKeesMNeonlDmfhB58fYuNq0of0iGFVtR/HzQfnd2+nHwT+ZI6tNK2ZgLTD5mVQ+vwjvda8ygZzW/LdPxRXSeTlqSDULA2b/ZdmfPg4s9b1AYPm4965y1JByOv" +
        "ds9m9vinH7eqgqWo4MVM3FGvfDYJavuuNVlSk9E6qCe1l4tWKl5Igl6+v6TOzCR9TxtYbrGSd+rh5Kx0L2k2hxQ5oZrm0vH/61XYt2EVeoe9cD+cfAIOzpWiDs9qSy5GUfNxkds11OP6+LhaM6IVd1" +
        "LXMeVGojtDeuJF3ZE5U9/uLSkqHo15jcaCmqFR87AXLT7q3fC51sy8DEdDPJFsxoHk6PfRe60WZp52+ELwTVgIQrWgonHXDi+XLPDltDP5XHszKq89VtNQ5MqtiglDa/M6rKijL4xSyTqVOpTaopyn" +
        "+5KDMcj8Rjw9ItMj8x1Vom/FDSN7wLq0+X6wy3Zz7tZclx1S/rBSt9JupV1KH3ZZfP76OXw+alBSy5tPXtl4Dv+TJt+gJzmlsbDZ5LS0tPSLSZN9aXRpfdU0O9VorS1Z3A5vz2rm+996fvmP7Um/Wx" +
        "qNzB8VktLS0t9N2tP8vwYAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA4Pr6Ew==";

    private const long Start = 133170048000000000;      // 2023-01-01T00:00:00Z

    internal static readonly (int EventId, long FileTime, int ProcessId, string Text, string Empty)[] Expected =
    [
        (1, Start + 1_234_567, 4001, "Autotest: ăâîșț < > & ' \" €", ""),
        (1102, Start + 10_000_000, 4002, "al doilea", "x"),
        (65535, Start + 20_000_000, 4003, "", ""),
    ];

    /// <summary>Read = the engine ran and every value was right; otherwise why it is not used here. Throws when the engine of this version does not work.</summary>
    public static (bool Read, string Detail) Run()
    {
        if (MotorIdentity.Sha256 is not { } sha256) return (false, MotorIdentity.MissingFromBuild);
        // a missing or changed file is a fault of the package, not of the station
        using (MotorIdentity.OpenVerified(MotorIdentity.InstalledPath, sha256)) { }
        var path = Path.Combine(Path.GetTempPath(), "la_selftest_" + Guid.NewGuid().ToString("N") + ".evtx");
        try
        {
            File.WriteAllBytes(path, LogBytes());
            MotorProcess motor;
            try { motor = MotorProcess.Start(path, CancellationToken.None); }
            catch (MotorException ex) { return (false, $"motorul rapid nu poate fi folosit pe această stație: {ex.Message}; jurnalele sunt citite cu cititorul Windows"); }
            using (motor)
                try { return (true, $"{Check(motor)}; motorul rulează {motor.Protection}"); }
                catch (MotorException ex) when (motor.ErrorText() is { Length: > 0 } said) { throw new MotorException($"{ex.Message} [{said}]", ex); }
        }
        finally { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    internal static byte[] LogBytes()
    {
        using var packed = new DeflateStream(new MemoryStream(Convert.FromBase64String(Log)), CompressionMode.Decompress);
        using var log = new MemoryStream();
        packed.CopyTo(log);
        return log.ToArray();
    }

    internal static string Check(IMotorReading motor)
    {
        for (int i = 0; i < Expected.Length; i++)
        {
            if (motor.Read() is not MotorRecord record) throw new InvalidDataException($"motorul rapid nu a dat evenimentul {i + 1} din {Expected.Length}");
            using var e = new XmlEvtxRecord(record.Xml, _ => null);
            var fields = new Dictionary<string, string>();
            e.ReadFields(fields);
            var got = (e.Id, e.TimeCreated?.ToFileTimeUtc() ?? 0, e.ProcessId ?? 0, fields.GetValueOrDefault("Text", "?"), fields.GetValueOrDefault("Gol", "?"));
            if (got != Expected[i] || (e.RecordId, e.ProviderName, e.LogName, e.MachineName, e.UserId) != (i + 1, "LogAnalyzer-Autotest", "LogAnalyzer/Autotest", "STATIE-SINTETICA", null))
                throw new InvalidDataException($"motorul rapid a dat alte valori pentru evenimentul {i + 1}: {got}");
        }
        if (motor.Read() is not null) throw new InvalidDataException("motorul rapid a dat mai multe evenimente decât are jurnalul");
        return $"{Expected.Length} events of a built-in log read by {MotorIdentity.FileName}, every value as written";
    }
}
