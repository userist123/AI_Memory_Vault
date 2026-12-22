using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// The file server rows come from the object, the access mask and the account of 4656 / 4663 / 5145: an extension is the end of a file name, not letters anywhere in the message.
    /// </summary>
    public class FileServerFieldsTests
    {
        private const string Read = "0x1", Write = "0x2", WriteAndAppend = "0x6", RenameOrDelete = "0x10000", ReadAndRun = "0x1200a9";

        private static List<FileServerAuditFinding> Analyze(params ParsedEvent[] events) => new FileServerAuditEngine().Analyze(events);
        private static ParsedEvent[] Files(int count, Func<int, ParsedEvent> one) => Enumerable.Range(0, count).Select(one).ToArray();

        [Fact]
        public void Reading_the_cryptography_libraries_of_net_is_not_ransomware()
        {
            const string folder = @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\";
            var names = new[] { "System.Security.Cryptography.dll", "System.Security.Cryptography.Algorithms.dll", "System.Security.Cryptography.Cng.dll", "System.Security.Cryptography.Csp.dll",
                "System.Security.Cryptography.Encoding.dll", "System.Security.Cryptography.OpenSsl.dll", "System.Security.Cryptography.Primitives.dll", "System.Security.Cryptography.X509Certificates.dll" };
            Assert.Empty(Analyze([.. names.Select(n => FileAccessed(folder + n, ReadAndRun))]));
            // an update of .NET replaces them: written and renamed in the same minute
            Assert.Empty(Analyze([.. names.Select(n => FileAccessed(folder + n, WriteAndAppend, "SYSTEM")), .. names.Select(n => FileAccessed(folder + n, RenameOrDelete, "SYSTEM"))]));
        }

        [Theory]
        [InlineData(".locked")]
        [InlineData(".crypto")]
        [InlineData(".LOCKED")]
        public void Many_different_files_written_with_such_an_extension_in_a_short_time_are_reported(string extension)
        {
            var row = Assert.Single(Analyze(Files(6, i => FileAccessed($@"D:\Date\raport_{i}.docx{extension}", WriteAndAppend, minute: i))));
            Assert.Contains("Ransomware", row.ActivityType);
            Assert.Equal(("High", "T1486", @"LAB\ana", Host), (row.Severity, row.MitreTechniqueId, row.AccessedBy, row.ServerHost));
            Assert.Contains("6 fișiere diferite", row.Description);
            Assert.Contains("nu arată dacă fișierele sunt criptate", row.Description);
            Assert.Equal(T0.AddMinutes(5), row.Timestamp);
        }

        [Fact]
        public void The_same_through_a_share_and_on_a_german_windows()
        {
            var row = Assert.Single(Analyze(Files(5, i => Translated(ShareAccessed(@"\\*\Date", $@"Contracte\contract_{i}.pdf.locked", Write, "user")))));
            Assert.Equal(("High", @"LAB\user"), (row.Severity, row.AccessedBy));
            Assert.Contains(@"\\*\Date\Contracte\contract_0.pdf.locked", row.SharePathOrFileName);
        }

        [Fact]
        public void An_event_exported_without_its_xml_is_read_from_the_labels_of_its_message() =>
            Assert.Equal(@"LAB\ana", Assert.Single(Analyze(Files(5, i => MessageOnly(FileAccessed($@"D:\Date\f{i}.locked", RenameOrDelete))))).AccessedBy);

        [Fact]
        public void Reads_a_few_files_one_file_many_times_or_files_over_a_long_time_are_not_reported()
        {
            Assert.Empty(Analyze(Files(50, i => FileAccessed($@"D:\Date\f{i}.locked", Read))));                                     // a backup reads them
            Assert.Empty(Analyze(Files(4, i => FileAccessed($@"D:\Date\f{i}.locked", Write))));
            Assert.Empty(Analyze(Files(200, i => FileAccessed(@"D:\Date\bază.locked", Write, minute: i / 40))));                    // a program that keeps writing its lock file
            Assert.Empty(Analyze(Files(12, i => FileAccessed($@"D:\Date\f{i}.locked", Write, minute: i * 60))));
            Assert.Empty(Analyze(Files(5, i => FileAccessed($@"D:\Date\f{i}.locked", Write, user: "user" + i))));                   // five people, one file each
        }

        [Theory]
        [InlineData(@"D:\Date\.locked\f{0}.docx")]                  // a folder
        [InlineData(@"D:\Date\plan.locked.{0}.docx")]               // the middle of the name
        [InlineData(@"D:\Date\f{0}.lockedout.txt")]
        [InlineData(@"D:\Date\cum deschid un fișier .locked {0}")]
        public void The_letters_elsewhere_in_the_path_are_not_the_extension(string path) =>
            Assert.Empty(Analyze(Files(20, i => FileAccessed(string.Format(path, i), Write))));

        [Fact]
        public void A_registry_key_or_an_event_without_an_access_mask_is_not_judged()
        {
            Assert.Empty(Analyze(Files(10, i => FileAccessed($@"\REGISTRY\MACHINE\SOFTWARE\App\k{i}.locked", Write, type: "Key"))));
            Assert.Empty(Analyze(Files(10, i => new ParsedEvent { EventId = 4663, TimeCreated = T0, MachineName = Host, Message = $@"Object Name: D:\Date\f{i}.locked with WriteData" })));
        }

        [Fact]
        public void Access_to_a_path_with_a_sensitive_name_is_one_row_for_an_account_and_accuses_nobody()
        {
            var rows = Analyze(
                FileAccessed(@"D:\Date\Confidential\contract.docx", Read, minute: 1), FileAccessed(@"D:\Date\Confidential\contract.docx", Read, minute: 2), ShareAccessed(@"\\*\Date", @"Contabilitate\salarii 2026.xlsx", Read, minute: 9),
                FileAccessed(@"D:\Date\Confidențial\plan.docx", Read, "user", minute: 3, id: 4656));
            Assert.Equal(2, rows.Count);
            var ana = rows.Single(r => r.AccessedBy == @"LAB\ana");
            Assert.Equal(("Info", "", T0.AddMinutes(9)), (ana.Severity, ana.MitreTechniqueId, ana.Timestamp));
            Assert.Contains("3 evenimente", ana.Description);
            Assert.Contains("2 căi diferite", ana.Description);
            Assert.Contains("nu știe dacă accesul era permis", ana.Description);
            Assert.Contains(@"D:\Date\Confidențial\plan.docx", rows.Single(r => r.AccessedBy == @"LAB\user").SharePathOrFileName);
        }

        [Fact]
        public void The_word_outside_the_path_is_not_an_access_to_a_sensitive_path() =>
            Assert.Empty(Analyze(FileAccessed(@"D:\Date\meniu.docx", Read, process: @"C:\Confidential\editor.exe"), FileAccessed(@"D:\Date\meniu.docx", Read, user: "salarii")));

        [Fact]
        public void A_new_finding_holds_nothing_invented()
        {
            var empty = new FileServerAuditFinding();
            Assert.Equal(("", "", ""), (empty.Severity, empty.ServerHost, empty.MitreTechniqueId));
            Assert.Equal(default, empty.Timestamp);
        }
    }
}
