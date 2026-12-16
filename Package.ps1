# Run in a clean source checkout after Build.ps1 and Test.ps1.
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$Build = (Join-Path $PSScriptRoot 'dist'),
    [string]$Media
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = ([xml](Get-Content SwitcherTool.csproj -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$' -or ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne "v$version")) {
    throw 'Tag and project version must match.'
}
if ((git status --porcelain) -or $LASTEXITCODE) { throw 'Expected a clean checkout' }
if (Test-Path -LiteralPath $Output) { throw 'Use an empty, new output path' }
$dir = (New-Item -ItemType Directory -Path $Output).FullName
$stage = (New-Item -ItemType Directory -Path "$dir-bin").FullName
Copy-Item -LiteralPath "$Build/SwitcherTool.exe","$Build/SHA256.txt",START.txt,LICENSE,THIRD-PARTY-NOTICES.md -Destination $stage
Copy-Item -LiteralPath Fonts/LICENSE.txt -Destination "$stage/Inter-LICENSE.txt"
$exe = Get-Item -LiteralPath "$stage/SwitcherTool.exe"
if ($exe.VersionInfo.ProductVersion.Split('+')[0] -ne $version -or
    (Get-Content "$stage/SHA256.txt" -Raw).Trim() -ne ((Get-FileHash $exe.FullName).Hash + '  SwitcherTool.exe')) {
    throw 'Build or checksum mismatch'
}
$windows = "$dir/Switcher-Tool-Windows-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $windows, [IO.Compression.CompressionLevel]::Fastest, $false)
git archive --format=zip "--output=$dir/Switcher-Tool-$version-source.zip" HEAD
if ($LASTEXITCODE) { throw 'Source archive failed' }
$clips = @{
    'Switcher-Tool-en.mp4'  = 'ff3ff53937bb0ec0a905084a26e5e9c2c617c7fea96bca38856241497614f495'
    'Switcher-Tool-en.webm' = '3b75250d91769b5aa13924a083d352cfea49e3a28657f436fd47a5a794be6609'
    'Switcher-Tool-ru.mp4'  = 'e93dbb7395c580934fdbea0a072a390e2129c30669f37657bebcbade729c6202'
    'Switcher-Tool-ru.webm' = 'cae1e7ab3093efe6a3d61eca1a9b38d96086103f2f52045f3d134c52566ce498'
}
foreach ($name in $clips.Keys) {
    $file = Join-Path $dir $name
    if ($Media) {
        Copy-Item -LiteralPath (Join-Path $Media $name) -Destination $file
    } else {
        Invoke-WebRequest "https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/download/v1.9.27/$name" -OutFile $file -MaximumRetryCount 2
    }
    if ((Get-FileHash $file).Hash -ne $clips[$name]) { throw "Invalid demo file: $name" }
}
$hashes = Get-ChildItem -LiteralPath $dir -File | Sort-Object Name | ForEach-Object {
    (Get-FileHash $_.FullName).Hash.ToLowerInvariant() + '  ' + $_.Name
}
if ($hashes.Count -ne 6) { throw 'Incomplete release' }
Set-Content -LiteralPath "$dir/SHA256SUMS.txt" -Value $hashes -Encoding ascii
$notes = Get-Content RELEASE.md -Raw -Encoding utf8
if (!$notes.Contains("/v$version/")) { throw 'Release notes are out of date' }
$notes += [Environment]::NewLine + 'SHA-256 · Windows x64  ' + [Environment]::NewLine + (Get-FileHash $windows).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$dir/RELEASE.md", $notes)
Write-Output "Packaged Switcher Tool $version"
