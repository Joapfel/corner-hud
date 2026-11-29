[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The 64-bit Windows .NET Framework C# compiler was not found.'
}

$output = Join-Path $PSScriptRoot 'out'
[void](New-Item -ItemType Directory -Force -Path $output)
$executable = Join-Path $output 'CornerHUD.exe'
$manifest = Join-Path $PSScriptRoot 'src\app.manifest'
$license = Join-Path $PSScriptRoot 'LICENSE'
$sources = (Get-ChildItem -File -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs').FullName
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /r:System.Net.Http.dll /r:System.Xml.Linq.dll /r:Microsoft.VisualBasic.dll "/win32manifest:$manifest" "/resource:$license,CornerHud.LICENSE" "/out:$executable" @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output $executable
