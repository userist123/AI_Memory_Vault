using System;
using System.Collections.Generic;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// Audit 2026-10-11 (docs/dfir/RESEARCH_2026-10-11_CSIRT_RAPORTARE.md §1.3): the NIS2 draft declared four mitigation measures as applied whatever the
    /// case said, counted deadlines from detection, addressed an e-mail address and hard-coded the sector; the MISP/STIX exports labelled every
    /// non-hash IOC as an IP address and every STIX IOC as a SHA-256 file hash.
    /// </summary>
    public class Nis2AndIocExportTests
    {
        private static readonly DateTime Now = new(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(IocType.IPv4, "10.0.0.5", "ip-dst", "[ipv4-addr:value = '10.0.0.5']")]
        [InlineData(IocType.IPv6, "fe80::1", "ip-dst", "[ipv6-addr:value = 'fe80::1']")]
        [InlineData(IocType.Domain, "rau.example", "domain", "[domain-name:value = 'rau.example']")]
        [InlineData(IocType.URL, "http://rau.example/x", "url", "[url:value = 'http://rau.example/x']")]
        [InlineData(IocType.Hash, "d41d8cd98f00b204e9800998ecf8427e", "md5", "[file:hashes.MD5 = 'd41d8cd98f00b204e9800998ecf8427e']")]
        [InlineData(IocType.Hash, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "sha256", "[file:hashes.'SHA-256' = 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855']")]
        public void Every_ioc_is_exported_as_what_it_is(IocType type, string value, string misp, string stix)
        {
            var ioc = new IocItem { Type = type, Value = value };
            Assert.Equal(misp, StixMispExportService.MispType(ioc));
            Assert.Equal(stix, StixMispExportService.StixPattern(ioc));
        }

        [Fact]
        public void Quotes_in_a_stix_value_are_escaped() =>
            Assert.Equal(@"[url:value = 'http://x/a\'b']", StixMispExportService.StixPattern(new IocItem { Type = IocType.URL, Value = "http://x/a'b" }));
    }
}
