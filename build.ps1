# Builds Lite2Connect.exe with the C# compiler that ships with Windows. Nothing to install.
#   .\build.ps1          build
#   .\build.ps1 -Test    build and run the tests
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
# This compiler cannot target arm64 directly: build AnyCPU and let app.manifest ask Windows to run it natively.
$csc = Join-Path $env:WINDIR 'Microsoft.NET\FrameworkArm64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe' }
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll'
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName

& $csc /nologo /codepage:65001 /warnaserror /optimize+ /target:winexe /platform:anycpu "/win32manifest:$root\app.manifest" "/win32icon:$root\app.ico" "/out:$root\Lite2Connect.exe" $refs $sources
if ($LASTEXITCODE -ne 0) { throw "build failed" }
"built Lite2Connect.exe"

if ($Test) {
    New-Item -ItemType Directory -Force (Join-Path $root 'out') | Out-Null
    $testExe = Join-Path $root 'out\Tests.exe'
    $testSources = @($sources) + (Join-Path $root 'tests\Tests.cs')
    & $csc /nologo /codepage:65001 /warnaserror /target:exe /platform:anycpu "/win32manifest:$root\app.manifest" /main:Lite2Connect.Tests "/out:$testExe" $refs $testSources
    if ($LASTEXITCODE -ne 0) { throw "test build failed" }
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "tests failed" }
}
