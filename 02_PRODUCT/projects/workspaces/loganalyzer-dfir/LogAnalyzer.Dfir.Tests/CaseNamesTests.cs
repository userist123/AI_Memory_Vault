using LogAnalyzer.Dfir.Case;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The folders and files of a case carry names that Windows accepts, whatever machine wrote them: a case is copied, archived and opened on Windows.</summary>
public sealed class CaseNamesTests
{
    [Theory]
    [InlineData("Import:prefetch", "Import_prefetch")]
    [InlineData("a<b>c\"d|e?f*g", "a_b_c_d_e_f_g")]
    [InlineData("x/y\\z", "x_y_z")]
    [InlineData("tab\tnew\nline", "tab_new_line")]
    [InlineData("  puncte...  ", "puncte")]
    [InlineData("", "_")]
    [InlineData("...", "_")]
    [InlineData("aux.log", "_aux.log")]
    [InlineData("NUL", "_NUL")]
    [InlineData("com1.evtx", "_com1.evtx")]
    [InlineData("auxiliar.log", "auxiliar.log")]
    [InlineData("Situație lunară.pdf", "Situație lunară.pdf")]
    public void A_name_of_a_case_is_one_that_Windows_accepts(string name, string expected) => Assert.Equal(expected, CaseWorkspace.SafeName(name));
}
