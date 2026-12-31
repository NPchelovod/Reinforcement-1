param([Parameter(Mandatory=$true)][string]$Core)
$ErrorActionPreference='Stop'

$vswhere = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
$sources=Get-ChildItem -LiteralPath $Core -Filter "*.cs" -File | Where-Object {$_.Name -match '^(0[1-6]|16|1[89]|2[0-46-9]|3[01])_'} | Select-Object -ExpandProperty FullName
& $compiler /nologo /langversion:7.3 /utf8output /optimize+ /main:MarchiSeed /out:MarchiSeed.exe "$PSScriptRoot/MarchiSeed.cs" "$Core\Verification\GraphComparison.cs" @sources
if($LASTEXITCODE -ne 0){throw 'build failed'}
