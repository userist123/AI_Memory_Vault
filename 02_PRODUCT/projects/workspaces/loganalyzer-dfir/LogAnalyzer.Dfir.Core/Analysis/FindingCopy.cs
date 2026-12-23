using System.Reflection;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The same finding with other words. A finding writes its sentences when it is made; what two views of one object say together is known only after they are joined. The copy starts from
/// <see cref="Finding.WithHost"/>, so it keeps every member, also the ones added later. Its lists are those of the original, which the caller replaces.
/// </summary>
internal static class FindingCopy
{
    private static readonly PropertyInfo What = Of(nameof(Finding.PlainWhat)), Details = Of(nameof(Finding.Description)), Reason = Of(nameof(Finding.ClassificationReason));

    private static PropertyInfo Of(string name) => typeof(Finding).GetProperty(name)!;

    internal static Finding With(Finding f, string? plainWhat = null, string? description = null, string? reason = null)
    {
        var copy = f.WithHost(f.Host);
        if (plainWhat is not null) What.SetValue(copy, plainWhat);
        if (description is not null) Details.SetValue(copy, description);
        if (reason is not null) Reason.SetValue(copy, reason);
        return copy;
    }
}
