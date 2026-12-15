param([string]$Output=(Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference='Stop'
$dotnet=Get-Command dotnet -ErrorAction SilentlyContinue
if(!$dotnet -and (Test-Path (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'))){$dotnet=Get-Item (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')}
if(!$dotnet){throw 'Install .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0'}
$executable=if($dotnet.Source){$dotnet.Source}else{$dotnet.FullName}
& $executable publish (Join-Path $PSScriptRoot 'SwitcherTool.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $Output
if($LASTEXITCODE -ne 0){throw 'Build failed'}
$hash=(Get-FileHash -LiteralPath (Join-Path $Output 'SwitcherTool.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $Output 'SHA256.txt'),$hash+'  SwitcherTool.exe'+[Environment]::NewLine)
