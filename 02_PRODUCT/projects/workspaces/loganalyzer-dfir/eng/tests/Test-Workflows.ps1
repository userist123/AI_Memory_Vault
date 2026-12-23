# Self-test of the workflows of the product (.github/workflows/loganalyzer-*.yml), by their text. The repository is public: what they print or keep is
# read by anyone, and what they are allowed to do is done with the rights of the repository.  pwsh eng/tests/Test-Workflows.ps1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$folder = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) '../../../../.github/workflows'
$script:failures = 0
function Assert-That([bool] $condition, [string] $what) {
    if ($condition) { Write-Host "  ok:   $what" } else { $script:failures++; Write-Host "  FAIL: $what" }
}
function Count([string] $text, [string] $pattern) { return [regex]::Matches($text, $pattern, 'Multiline').Count }

$files = @(Get-ChildItem -LiteralPath $folder -Filter 'loganalyzer-*.yml')
Assert-That ($files.Count -ge 3) "the workflows are found ($($files.Count))"
foreach ($file in $files) {
    $text = [IO.File]::ReadAllText($file.FullName) -replace "`r`n", "`n"
    $code = (@($text.Split("`n") | Where-Object { $_ -notmatch '^\s*#' }) -join "`n")      # comments may name what the steps may not do
    $name = $file.Name
    Assert-That ((Count $code '^\s*permissions:') -eq 1 -and $code -match '(?m)^permissions:\n  contents: read\n\S?' -and $code -notmatch '(?m)^\s+[a-z-]+: write\b') "$($name): may only read the repository"
    Assert-That ((Count $code '^\s+(- )?uses: ') -gt 0 -and (Count $code '^\s+(- )?uses: ') -eq (Count $code '^\s+(- )?uses: [\w./-]+@[0-9a-f]{40}( |$)')) "$($name): every action is pinned by its commit"
    Assert-That ((Count $code '^\s+uses: actions/checkout@') -eq (Count $code '^\s+persist-credentials: false$')) "$($name): no checkout leaves the token on the disk"
    Assert-That ((Count $code '^    runs-on: ') -gt 0 -and (Count $code '^    runs-on: ') -eq (Count $code '^    timeout-minutes: \d+')) "$($name): every job has a time limit"
    Assert-That ($code -notmatch 'continue-on-error|\|\| *true\b') "$($name): no step is allowed to fail in silence"
    Assert-That ((Count $code 'actions/upload-artifact@') -eq (Count $code '^\s+retention-days: \d+')) "$($name): every artifact has a date to disappear"
    # The secrets belong to steps that only a release tag starts, in a job whose environment the owner can protect.
    foreach ($job in [regex]::Split($code, '(?m)^  (?=[\w-]+:$)') | Where-Object { $_ -match '\bsecrets\.' }) {
        Assert-That ($job -match "(?m)^    environment: \$\{\{ startsWith\(github\.ref, 'refs/tags/loganalyzer-v'\) && 'loganalyzer-release' \|\| '' \}\}$") "$($name): the job with secrets has the protected environment: $($job.Split(':')[0])"
        foreach ($step in [regex]::Split($job, '(?m)^      - ') | Where-Object { $_ -match '\bsecrets\.' }) {
            $title = $step.Split("`n")[0]
            Assert-That ($step -match "(?m)^        if: github\.event_name != 'pull_request' && startsWith\(github\.ref, 'refs/tags/loganalyzer-v'\)$") "$($name): only at a release tag, because it has secrets: $title"
        }
    }
    foreach ($m in [regex]::Matches($code, '(?m)^\s+E2E_PRINT_\w+: (.+)$')) {
        Assert-That ($m.Groups[1].Value -ceq '${{ github.event_name == ''workflow_dispatch'' && inputs.print_pictures }}') "$($name): pictures reach the log only when a person asks for them ($($m.Value.Trim()))"
    }
}

# The step that looks at what was published, run as the workflow has it. A package of "Retea" or "Internet" without the collection script, or with another
# one than the program was built with, starts, passes its self-test and then refuses to collect; the package of "Insula" must not have the script at all.
$lines = [IO.File]::ReadAllLines((Join-Path $folder 'loganalyzer-dfir-build.yml'))
$at = [Array]::IndexOf($lines, '      - name: Verify publish output')
$step = for ($n = $at + 3; $n -lt $lines.Count -and ($lines[$n] -match '^          ' -or -not $lines[$n].Trim()); $n++) { $lines[$n] -replace '^          ', '' }
Assert-That ($at -ge 0 -and $lines[$at + 2] -ceq '        run: |' -and $step) 'the step that looks at what was published is in the workflow in the expected form'
$pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue)?.Source ?? (Get-Process -Id $PID).Path
$tree = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "workflows-$([guid]::NewGuid().ToString('N'))")).FullName
$saved = $env:EDITION
function Set-File([string] $path, [string] $text) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent (Join-Path $tree $path)) | Out-Null
    [IO.File]::WriteAllText((Join-Path $tree $path), $text)
}
Push-Location $tree
try {
    Set-File 'step.ps1' ("`$ErrorActionPreference = 'stop'`n" + ($step -join "`n"))
    Set-File 'eng/Assert-MotorInPackage.ps1' 'exit 0'      # the engine has its own self-test
    Set-File 'LogAnalyzer.Response/Scripts/AuditCollector.ps1' 'colectare'
    foreach ($kind in 'sigma', 'yara') { Set-File "LogAnalyzer.Dfir.Core/Rules/$kind/regula" 'x' }
    foreach ($case in @(
            @{ Edition = 'LogAnalyzer.Retea'; Collector = 'colectare'; Good = $true; What = 'a package with the collection script of this tree is accepted' }
            @{ Edition = 'LogAnalyzer.Internet'; Collector = ''; Good = $false; What = 'a package without the collection script is refused' }
            @{ Edition = 'LogAnalyzer.Retea'; Collector = 'altceva'; Good = $false; What = 'a package with another collection script is refused' }
            @{ Edition = 'LogAnalyzer.Standalone'; Collector = ''; Good = $true; What = '"Insula" without a collection script is accepted' }
            @{ Edition = 'LogAnalyzer.Standalone'; Collector = 'colectare'; Good = $false; What = '"Insula" with a collection script is refused' })) {
        Remove-Item -LiteralPath (Join-Path $tree 'publish') -Recurse -Force -ErrorAction SilentlyContinue
        $out = "publish/$($case.Edition)/win-x64"
        foreach ($f in "$($case.Edition).exe", 'Categories/a.json', 'Rules/sigma/regula', 'Rules/yara/regula', 'native-libraries.sha256', 'e_sqlcipher.dll') { Set-File "$out/$f" 'x' }
        if ($case.Collector) { Set-File "$out/Scripts/AuditCollector.ps1" $case.Collector }
        $env:EDITION = $case.Edition
        $log = & $pwsh -NoProfile -File (Join-Path $tree 'step.ps1') *>&1 | Out-String
        $right = if ($case.Good) { $LASTEXITCODE -eq 0 } else { $LASTEXITCODE -eq 1 -and $log -match '::error::Scripts/AuditCollector\.ps1' }
        Assert-That $right "$($case.What) (exit $LASTEXITCODE)"
    }
}
finally {
    Pop-Location
    $env:EDITION = $saved
    Remove-Item -LiteralPath $tree -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:failures -gt 0) { exit 1 }
exit 0
