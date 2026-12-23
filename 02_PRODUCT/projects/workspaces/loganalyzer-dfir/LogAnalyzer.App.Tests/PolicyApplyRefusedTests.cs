using System;
using System.IO;
using System.Reflection;
using LogAnalyzer.Dfir.Compliance;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests
{
    /// <summary>„Aplică planul…” is refused before the question, and is off with the reason, when the policy cannot be applied.</summary>
    public sealed class PolicyApplyRefusedTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "ladfir_refused_" + Guid.NewGuid().ToString("N"));

        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

        private const string Text = """
            policy: { id: R, version: '1', title: t, author: a }
            controls:
              - id: C
                title: 'HKLM\Software\Test\V'
                detection: { type: registry, hive: HKLM, key: 'Software\Test', value: V, value_type: dword }
                desired_state: { equals: '1' }
                remediation: set
                verification: reread
            """;

        [Fact]
        public void A_policy_that_is_not_approved_is_refused_without_a_question()
        {
            Directory.CreateDirectory(_root);
            var file = Path.Combine(_root, "p.lapolicy");
            File.WriteAllText(file, Text);
            var vm = new PolicyViewModel();
            var bench = new PolicyWorkbench(_root, Array.Empty<ISettingProvider>(), () => @"STATIE\admin1");
            typeof(PolicyViewModel).GetField("_bench", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, bench);
            bench.Register(PolicyLoader.LoadFile(file));
            typeof(PolicyViewModel).GetMethod("Open", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, new object[] { file });

            Assert.False(vm.CanApply);
            Assert.Contains("„Ciornă”", vm.ApplyBlockedReason);
            vm.ApplyPlanCommand.Execute(null);   // a confirmation window would fail the test here
            Assert.Equal(vm.ApplyBlockedReason, vm.Status);
            Assert.Contains("stare: Ciornă", vm.PolicyInfo);
        }

        [Fact]
        public void The_plan_title_is_the_name_of_the_setting_when_the_policy_only_has_the_path()
        {
            var setting = new SettingRef("secpol", "", "", "LockoutBadCount", "");
            ControlPlan Row(string title) => new("C", title, setting, "5", "5", null, null, ControlState.NonCompliant, PlannedAction.Manual, "", "", "");
            Assert.Equal("Pragul de blocare a contului", PolicyPlanTitleConverter.Title(Row("Politică de cont: LockoutBadCount")));
            Assert.Equal("Titlul unității", PolicyPlanTitleConverter.Title(Row("Titlul unității")));
            Assert.Equal("Nesatisfăcut", PolicyWords.Assessed(ComplianceResult.NotSatisfied));
        }
    }
}
