$ErrorActionPreference = 'Stop'
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
}
$out = Join-Path $PSScriptRoot 'build'
$null = New-Item -ItemType Directory -Force $out
Push-Location $PSScriptRoot
try {
    $common = @('/nologo', '/optimize+', '/codepage:65001', '/r:System.Web.Extensions.dll')
    $monitor = @('src\State.cs', 'src\Sampler.cs', 'src\ProcessTable.cs', 'src\ActivityLog.cs')
    & $compiler @common /target:winexe /out:build\LoadWatch.Tray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll @monitor src\MetricFeed.cs src\Profiles.cs src\Overlay.cs src\Details.cs src\Charts.cs
    if ($LASTEXITCODE -ne 0) { throw 'Tray compilation failed.' }
    & $compiler @common /target:exe /out:build\loadwatch.exe @monitor src\Cli.cs
    if ($LASTEXITCODE -ne 0) { throw 'CLI compilation failed.' }
    Copy-Item -Path profiles -Destination $out -Recurse -Force
    Write-Host "Built LoadWatch.Tray.exe, loadwatch.exe and profiles in $out"
} finally {
    Pop-Location
}
