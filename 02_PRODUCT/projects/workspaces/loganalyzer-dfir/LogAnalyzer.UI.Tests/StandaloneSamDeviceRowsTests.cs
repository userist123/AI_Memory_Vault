using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The rows about storage media of „Conturi locale și USB”: a long history of sticks costs little for each, and every id is shown as it always was.</summary>
    public class StandaloneSamDeviceRowsTests
    {
        private static ParsedEvent Disk(string id, int minute = 0, string? station = Host, string name = "Stick")
        {
            var e = DeviceRecognised(id, name, "DiskDrive", "{4d36e967-e325-11ce-bfc1-08002be10318}", @"USBSTOR\Disk", minute);
            e.MachineName = station;
            return e;
        }

        private static List<StandaloneSamFinding> Rows(IEnumerable<ParsedEvent> events) =>
            new StandaloneSamAuditEngine().Analyze(events).Where(f => f.Category == StandaloneSamAuditEngine.StorageCategory).ToList();

        /// <summary>In bytes and not in seconds: the same on a busy machine. The name of the model was made safe to show again for every stick (six regular expressions each time).</summary>
        [Fact]
        public void Five_thousand_sticks_of_one_model_cost_little_each_and_keep_their_order()
        {
            static string Id(int i) => $@"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1\SN{i:D8}&0";
            Rows([Disk(Id(0))]);   // what is made ready once for the whole program
            var events = Enumerable.Range(0, 5_000).Select(i => Disk(Id(i), i)).ToList();

            long before = GC.GetAllocatedBytesForCurrentThread();
            var rows = Rows(events);
            long each = (GC.GetAllocatedBytesForCurrentThread() - before) / events.Count;

            Assert.Equal(Enumerable.Range(0, 5_000).Select(i => $"Lab Stick, seria SN{i:D8}"), rows.Select(r => r.TargetAccountOrResource));
            Assert.Contains($"Identificatorul: „{Id(4_999)}”. ", rows[^1].Description);
            Assert.True(each < BytesForEach, $"{each} bytes for each device");
        }

        private const long BytesForEach = 9_000;

        [Theory]
        [InlineData(@"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1\SN00000001&0")]
        [InlineData(@"USBSTOR\Disk&Ven_Lab&Prod_USB stick mare&Rev_1\SN 2 password=secret1&0")]
        [InlineData("USBSTOR\\Disk&Ven_Lab&Prod_Stick&Rev_1\\SN\u202E3&0")]
        [InlineData(@"USBSTOR\Disk&Ven_Lab&Prod_PPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPP&Rev_1\SN4&0")]
        public void An_id_is_shown_with_what_it_hides_made_visible_and_its_passwords_hidden(string id)
        {
            var row = Assert.Single(Rows([Disk(id)]));
            Assert.Contains($"Identificatorul: „{EventFacts.Shown(id, 200)}”. ", row.Description);
            Assert.DoesNotContain("secret1", row.Description + row.TargetAccountOrResource, StringComparison.Ordinal);
            Assert.DoesNotContain('\u202E', row.Description + row.TargetAccountOrResource);
        }

        /// <summary>The first event of a stick is often the USB device, which does not name the model: the model, the id and the serial are those of its disk.</summary>
        [Fact]
        public void A_stick_seen_first_as_a_usb_device_has_the_model_and_the_serial_of_its_disk()
        {
            const string usb = @"USB\VID_0951&PID_1666\", disk = @"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1\";
            var named = Assert.Single(Rows([Disk(usb + "SN5", 0), Disk(disk + "SN5&0", 1)]));
            Assert.Equal("Lab Stick, seria SN5", named.TargetAccountOrResource);

            // no serial of its own: Windows makes up two unrelated ids, joined by the time
            var unnamed = Assert.Single(Rows([Disk(usb + "6&1a2b3c&0&1", 0), Disk(disk + "7&4d5e6f&0", 1)]));
            Assert.Equal("Lab Stick, fără serie proprie", unnamed.TargetAccountOrResource);

            // the history of the registry, loaded from a table that does not name the station, is the same stick
            var joined = Assert.Single(Rows([Disk(disk + "SN6&0", 0), Disk(disk + "SN6&0", 5, "necunoscută")]));
            Assert.Contains("Aceeași serie apare și într-un tabel care nu numește stația", joined.Description);
            Assert.Equal(2, Rows([Disk(disk + "SN6&0", 0), Disk(disk + "SN6&0", 5, "LAB-PC2")]).Count);
        }
    }
}
