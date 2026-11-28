$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
Push-Location $PSScriptRoot
try {
    & $compiler /nologo /codepage:65001 /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /main:LoadWatch.Checks /out:build\checks.exe src\*.cs tests\Checks.cs
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
    & .\build\checks.exe
    if ($LASTEXITCODE -ne 0) { throw 'Checks failed.' }
} finally {
    Pop-Location
}
