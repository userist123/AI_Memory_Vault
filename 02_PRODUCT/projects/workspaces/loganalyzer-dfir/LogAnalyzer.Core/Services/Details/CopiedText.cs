using System;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>
    /// Versions before 1.0.0 stored with each Security event an English text of a commercial web site (all rights reserved). Old working
    /// databases still hold it; it is recognised by the reference stored beside it and is not shown.
    /// </summary>
    public static class CopiedText
    {
        public static bool From(ParsedEvent ev) => ev.ReferenceUrl?.Contains("ultimatewindowssecurity", StringComparison.OrdinalIgnoreCase) == true;
    }
}
