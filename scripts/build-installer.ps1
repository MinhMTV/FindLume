param([switch]$SkipPublish, [string]$PublishDirectory)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publish = if ([string]::IsNullOrWhiteSpace($PublishDirectory)) { Join-Path $repo 'artifacts\publish\win-x64' } else { [System.IO.Path]::GetFullPath($PublishDirectory) }
$installer = Join-Path $repo 'artifacts\installer'
if (-not $SkipPublish) {
    dotnet publish (Join-Path $repo 'src\Findlume.Desktop\Findlume.Desktop.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false --artifacts-path (Join-Path $repo 'artifacts\build-installer') -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed with exit code $LASTEXITCODE." }
}
if (-not (Test-Path (Join-Path $publish 'Findlume.Desktop.exe'))) { throw "Publish output is missing Findlume.Desktop.exe: $publish" }
$iscc = (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue)?.Source
if (-not $iscc) {
    $candidate = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    if (Test-Path $candidate) { $iscc = $candidate }
}
if (-not $iscc) {
    $candidate = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
    if (Test-Path $candidate) { $iscc = $candidate }
}
if (-not $iscc) { throw 'Inno Setup 6 is required. Install it from https://jrsoftware.org/isinfo.php, then rerun this script.' }
New-Item -ItemType Directory -Force -Path $installer | Out-Null
& $iscc "/DPublishDir=$publish" (Join-Path $repo 'installer\Findlume.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
Write-Output (Join-Path $installer 'Findlume-Setup.exe')
