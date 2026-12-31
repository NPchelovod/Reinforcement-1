param([string]$Core)
$ErrorActionPreference="Stop"
Set-Location -LiteralPath $PSScriptRoot
$vswhere = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
$sources=Get-ChildItem -LiteralPath $Core -Filter "*.cs" -File | Where-Object {$_.Name -match '^(0[1-5]|16|1[89]|2[0-46-9]|3[01])_'} | Select-Object -ExpandProperty FullName
$f=Get-Content -LiteralPath (Join-Path $Core '06_AspFractalSettings.cs') -Encoding UTF8 -Raw
$t='var pipes = new List<(double Area, double Inertia)>(PipeCatalog);'
if(!$f.Contains($t)){throw 'Catalog hook missing'}
$f.Replace($t,'if(AllowedTrussPipes=="SQ") return Grid.Cat; '+$t) | Set-Content -LiteralPath LocalSettings.cs -Encoding utf8
& $compiler /nologo /langversion:7.3 /utf8output /optimize+ /main:Grid /out:Trial.exe Trial.cs LocalSettings.cs "$Core\Verification\GraphComparison.cs" @sources
if($LASTEXITCODE -ne 0){throw 'build failed'}