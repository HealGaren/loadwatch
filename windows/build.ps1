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
    & $compiler @common /target:winexe /out:build\LoadWatch.Tray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll src\State.cs src\Sampler.cs src\PcMonitor.cs src\Overlay.cs
    if ($LASTEXITCODE -ne 0) { throw 'Tray compilation failed.' }
    & $compiler @common /target:exe /out:build\loadwatch.exe src\State.cs src\Cli.cs
    if ($LASTEXITCODE -ne 0) { throw 'CLI compilation failed.' }
    Write-Host "Built LoadWatch.Tray.exe and loadwatch.exe in $out"
} finally {
    Pop-Location
}
