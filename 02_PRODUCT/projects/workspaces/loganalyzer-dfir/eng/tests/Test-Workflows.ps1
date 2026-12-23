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
    # The secrets belong to steps that a pull request cannot start.
    foreach ($step in [regex]::Split($code, '(?m)^      - ') | Where-Object { $_ -match '\bsecrets\.' }) {
        $title = $step.Split("`n")[0]
        Assert-That ($step -match "(?m)^        if: github\.event_name != 'pull_request'$") "$($name): not in a pull request, because it has secrets: $title"
    }
    foreach ($m in [regex]::Matches($code, '(?m)^\s+E2E_PRINT_\w+: (.+)$')) {
        Assert-That ($m.Groups[1].Value -ceq '${{ github.event_name == ''workflow_dispatch'' && inputs.print_pictures }}') "$($name): pictures reach the log only when a person asks for them ($($m.Value.Trim()))"
    }
}
if ($script:failures -gt 0) { exit 1 }
exit 0
