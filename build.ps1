$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The .NET Framework C# compiler was not found.'
}
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$source = Join-Path $root 'TrainStudioHybrid.cs'
$gui = Join-Path $dist 'TrainStudioHybrid.exe'
$cli = Join-Path $dist 'TrainStudioHybrid.Console.exe'
& $compiler /nologo /target:winexe /codepage:65001 /out:$gui /r:System.Windows.Forms.dll /r:System.Drawing.dll $source
if ($LASTEXITCODE -ne 0) { throw 'GUI build failed.' }
& $compiler /nologo /target:exe /codepage:65001 /out:$cli /r:System.Windows.Forms.dll /r:System.Drawing.dll $source
if ($LASTEXITCODE -ne 0) { throw 'CLI build failed.' }
$zip = Join-Path $dist 'Archolos_2.0.4_TrainStudioHybrid_1.0.3.zip'
$files = @($gui, $cli, (Join-Path $root 'README.md'), (Join-Path $root 'CHANGELOG.md'), (Join-Path $root 'build.ps1'), $source, (Join-Path $root 'TestHarness.cs'), (Join-Path $root 'VerifyReal.cs'), (Join-Path $root 'StatusTests.cs'), (Join-Path $root 'OnlineTests.cs'), (Join-Path $root 'GothicMOD-License.txt'))
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
Write-Host "Release package: $zip"
Get-FileHash -LiteralPath $zip -Algorithm SHA256
