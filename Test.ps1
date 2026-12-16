param(
    [string]$Executable = (Join-Path $PSScriptRoot 'dist\SwitcherTool.exe'),
    [string]$Output = (Join-Path $PSScriptRoot 'test-output'),
    [switch]$WithCli,
    [switch]$CheckPortableCli,
    [switch]$EmptyInstallOnly,
    [switch]$WithAutoInstall
)
$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $Executable).FullName
$root = Join-Path ([IO.Path]::GetFullPath($Output)) ([Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
[IO.File]::WriteAllText((Join-Path $root 'empty.json'), '[]')
$checks = @('smoke','verify-release','verify-display','verify-notes-layout','ui-smoke')
if ($WithCli -or $CheckPortableCli) { $checks += 'verify-cli' }
if ($WithAutoInstall) { $checks += 'verify-portable' }
if ($EmptyInstallOnly) { $checks = @('verify-empty') }
foreach ($test in $checks) {
    $dir = Join-Path $root $test
    $arguments = '--' + $test + ' "' + $dir + '"'
    if ($test -eq 'ui-smoke') { $arguments += ' "' + (Join-Path $root 'empty.json') + '"' }
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $timeout = if ($test -eq 'verify-portable') { 600000 } else { 120000 }
    if (!$process.WaitForExit($timeout)) { throw "$test timed out" }
    if ($process.ExitCode -ne 0 -or (Test-Path -LiteralPath "$dir\failure.txt")) { throw "$test failed. See $dir" }
    $results = @(Get-ChildItem -LiteralPath $dir -File -Filter '*result*')
    if (!$results.Count) { throw "$test returned no evidence" }
    foreach ($result in $results) {
        $value = Get-Content -LiteralPath $result.FullName -Raw
        if ($result.Extension -eq '.json') {
            if (($value | ConvertFrom-Json).Pass -ne $true) { throw "$test failed its assertions" }
            if ($test -eq 'verify-cli' -and $CheckPortableCli) {
                $cli = $value | ConvertFrom-Json
                if (!$cli.PackageDiscovery -or $cli.Version -ne 'codex-cli 0.177.4' -or $cli.Desktop) {
                    throw 'CLI test did not use the isolated Windows package without Desktop'
                }
                Write-Output "Validated $($cli.Version) without Desktop. Prompts: $($cli.Prompts), copies: $($cli.Copies)"
            }
        } elseif ($value -notmatch '^PASS') { throw "$test failed its assertions" }
    }
    Write-Output "PASS $test"
}
Write-Output "Results in $root"
