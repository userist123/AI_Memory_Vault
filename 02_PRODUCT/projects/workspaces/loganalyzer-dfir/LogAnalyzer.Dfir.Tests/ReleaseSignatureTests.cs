using Xunit;
using LogAnalyzer.Dfir.Integrity;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Release signature self-check, decision logic (the Windows verifier is a parameter here). Numbers follow the threat model probes.</summary>
public sealed class ReleaseSignatureTests
{
    private const string Mine = "0123456789ABCDEF0123456789ABCDEF01234567";
    private const string Other = "FEDCBA9876543210FEDCBA9876543210FEDCBA98";
    // The application's own check of the signature must also succeed; its cases are in LogAnalyzer.App.Tests (EmbeddedSignatureTests).
    private static SignatureCheck Signed(string thumbprint) =>
        new(SignatureState.Valid, thumbprint, "Editor", Embedded: new(true, thumbprint, "Editor"));

    private static ReleaseSignatureDecision Eval(string? expected, SignatureCheck check, bool covers = true) =>
        ReleaseSignature.Evaluate(expected, "app.exe", _ => check, covers);

    [Fact]
    public void A_valid_signature_by_an_expected_signer_is_allowed_and_names_the_signer()
    {
        var d = Eval(Other + ";" + Mine, Signed(Mine));
        Assert.Equal(ReleaseSignatureVerdict.Allowed, d.Verdict);
        Assert.Equal("verificată la pornire: semnat de Editor", d.DisplayText);
        Assert.StartsWith("CHECK release-signature: ok ", ReleaseSignature.CheckLine(d));
    }

    [Fact]
    public void Probe1_a_patched_executable_is_refused()
    {
        var d = Eval(Mine, new(SignatureState.Invalid, Mine));
        Assert.Equal(ReleaseSignatureVerdict.Refused, d.Verdict);
        Assert.Contains("modificat după semnare", d.Message);
        Assert.StartsWith("CHECK release-signature: REFUSED (exit 5) ", ReleaseSignature.CheckLine(d));
    }

    [Fact]
    public void Probe2_a_valid_signature_by_another_certificate_is_refused()
    {
        Assert.Equal(ReleaseSignatureVerdict.Refused, Eval(Mine, Signed(Other)).Verdict);
        Assert.Equal(ReleaseSignatureVerdict.Refused, Eval(Mine, new(SignatureState.Valid)).Verdict);   // no thumbprint read
    }

    [Theory]
    [InlineData(SignatureState.Unknown)]
    [InlineData(SignatureState.Unsigned)]
    [InlineData(SignatureState.Invalid)]
    [InlineData(SignatureState.Untrusted)]
    [InlineData((SignatureState)99)]
    public void Probe3_these_windows_answers_are_refused_even_when_the_own_check_succeeds(SignatureState state) =>
        Assert.Equal(ReleaseSignatureVerdict.Refused, Eval(Mine, new(state, Mine, Embedded: new(true, Mine))).Verdict);

    [Theory]
    [InlineData(SignatureState.Valid)]
    [InlineData(SignatureState.ChainNotInstalled)]
    [InlineData(SignatureState.Expired)]
    public void Without_a_successful_own_check_nothing_is_allowed(SignatureState state)
    {
        foreach (var own in new EmbeddedSignatureResult?[] { null, new(false, Mine, Detail: "amprentă diferită"), new(true, Other), new(true, null) })
            Assert.Equal(ReleaseSignatureVerdict.Refused, Eval(Mine, new(state, Mine, Embedded: own)).Verdict);
    }

    [Fact]
    public void A_pinned_signature_without_an_installed_chain_is_allowed_and_says_so()
    {
        var d = Eval(Mine, new(SignatureState.ChainNotInstalled, Embedded: new(true, Mine, "Editor")));
        Assert.Equal(ReleaseSignatureVerdict.Allowed, d.Verdict);
        Assert.Contains($"certificatul editorului (amprenta {Mine})", d.DisplayText);
        Assert.Contains("lanțul de încredere al certificatului nu este instalat pe această stație (obișnuit pe o stație izolată)", d.DisplayText);
        Assert.DoesNotContain("de încredere pe", d.Message);
        var expired = Eval(Mine, new(SignatureState.Expired, Embedded: new(true, Mine)));
        Assert.Equal(ReleaseSignatureVerdict.Allowed, expired.Verdict);
        Assert.Contains(ReleaseSignature.ExpiredText, expired.DisplayText);
        Assert.DoesNotContain("nu este instalat", expired.DisplayText);
    }

    [Fact]
    public void A_file_that_was_not_checked_is_not_called_unsigned()
    {
        var d = Eval(null, new(SignatureState.Unknown));
        Assert.Equal(ReleaseSignatureVerdict.NotConfigured, d.Verdict);
        Assert.Contains("nu a fost verificată", d.DisplayText);
        Assert.DoesNotContain("nesemnat", d.DisplayText);
    }

    [Fact]
    public void The_windows_verifier_maps_only_the_chain_and_validity_answers_to_the_states_the_own_check_can_complete()
    {
        var source = File.ReadAllText(Path.Combine(TestRepo.Root(), "LogAnalyzer.Dfir.Windows", "Native", "SelfSignature.cs"));
        Assert.Contains("unchecked((int)0x800B0109) or unchecked((int)0x800B010A) => SignatureState.ChainNotInstalled", source);
        Assert.Contains("unchecked((int)0x800B0101) => SignatureState.Expired", source);
        Assert.Contains("unchecked((int)0x800B0111) or unchecked((int)0x800B0004) => SignatureState.Untrusted", source);
        Assert.DoesNotContain("0x800B010C", source);   // revoked: falls to Unknown, which is refused
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Probe3_an_unknown_executable_path_is_refused_without_calling_the_verifier(string? path) =>
        Assert.Equal(ReleaseSignatureVerdict.Refused,
            ReleaseSignature.Evaluate(Mine, path, _ => throw new InvalidOperationException("must not be called")).Verdict);

    [Fact]
    public void Probe3_an_exception_in_the_check_is_refused_with_an_expectation_and_only_reported_without_one()
    {
        Func<string, SignatureCheck> broken = _ => throw new DllNotFoundException("wintrust.dll");
        var d = ReleaseSignature.Evaluate(Mine, "app.exe", broken);
        Assert.Equal(ReleaseSignatureVerdict.Refused, d.Verdict);
        Assert.Contains(nameof(DllNotFoundException), d.Message);
        Assert.Equal(ReleaseSignatureVerdict.NotConfigured, ReleaseSignature.Evaluate(null, "app.exe", broken).Verdict);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_a_compiled_expectation_the_start_is_allowed_and_labelled(string? expected)
    {
        var d = Eval(expected, new(SignatureState.Unsigned));
        Assert.Equal(ReleaseSignatureVerdict.NotConfigured, d.Verdict);
        Assert.Equal("versiune fără semnătură digitală: verificarea semnăturii nu este configurată", d.DisplayText);
        var signed = Eval(expected, Signed(Mine));
        Assert.DoesNotContain("nesemnat", signed.DisplayText);      // never "unsigned" for a signed file
        Assert.DoesNotContain("verificată la pornire", signed.DisplayText);
    }

    [Fact]
    public void A_signature_that_does_not_cover_the_application_code_is_refused() =>
        Assert.Equal(ReleaseSignatureVerdict.Refused, Eval(Mine, Signed(Mine), covers: false).Verdict);

    [Theory]
    [InlineData(";;" + Mine + ";;")]
    [InlineData("  01 23 45 67 89 ab cd ef 01 23 45 67 89 ab cd ef 01 23 45 67  ")]
    [InlineData("\u200e0123456789abcdef\u200b0123456789abcdef01234567\ufeff")]
    [InlineData("garbage;\t" + Mine + "\r\n")]
    public void Probe8_separators_spaces_hidden_characters_and_case_are_normalised(string expected) =>
        Assert.Equal(ReleaseSignatureVerdict.Allowed, Eval(expected, Signed(Mine.ToLowerInvariant())).Verdict);

    [Theory]
    [InlineData(";")]
    [InlineData("   ")]
    [InlineData("\u200b")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456")]       // 39
    [InlineData("0123456789ABCDEF0123456789ABCDEF012345678")]     // 41
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456G")]
    [InlineData("01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67")]
    [InlineData(Mine + "," + Other)]
    [InlineData("\uff10123456789ABCDEF0123456789ABCDEF01234567")]  // full-width zero
    public void Probe8_a_non_empty_list_without_a_well_formed_thumbprint_is_refused_not_ignored(string expected)
    {
        var d = Eval(expected, Signed(Mine));
        Assert.Equal(ReleaseSignatureVerdict.Refused, d.Verdict);
        Assert.Contains("nicio amprentă", d.Message);
    }

    [Fact]
    public void The_expectation_is_read_from_the_assembly_metadata()
    {
        // The test assembly is not an application assembly: Directory.Build.props never stamps it.
        Assert.Null(ReleaseSignature.ExpectedFrom(typeof(ReleaseSignatureTests).Assembly));
        var root = TestRepo.Root();
        var props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        Assert.Contains($"<_Parameter1>{ReleaseSignature.MetadataKey}</_Parameter1>", props);
        Assert.Contains($"$({ReleaseSignature.MetadataKey})", props);
    }

    [Fact]
    public void Probe4_and_6_the_windows_verifier_checks_the_embedded_file_signature_without_retrieval()
    {
        var source = File.ReadAllText(Path.Combine(TestRepo.Root(), "LogAnalyzer.Dfir.Windows", "Native", "SelfSignature.cs"));
        Assert.Contains("NewData(WTD_CHOICE_FILE", source);
        Assert.Contains("WTD_REVOCATION_CHECK_NONE", source);
        Assert.DoesNotContain("WTD_CHOICE_CATALOG", source);
        Assert.DoesNotContain("System.Net", source);
    }

    [Fact]
    public void Probe7_the_check_runs_in_the_static_constructor_before_the_native_libraries()
    {
        var app = File.ReadAllText(Path.Combine(TestRepo.Root(), "LogAnalyzer.App", "App.xaml.cs"));
        int check = app.IndexOf("VerifyReleaseSignatureOrExit();", StringComparison.Ordinal);
        int native = app.IndexOf("VerifyNativeLibrariesOrExit();", StringComparison.Ordinal);
        Assert.True(check > app.IndexOf("static App()", StringComparison.Ordinal) && check < native);
    }
}
