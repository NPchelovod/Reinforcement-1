$ErrorActionPreference='Stop'
$var=Split-Path $PSScriptRoot -Parent
$sapr=Split-Path $var -Parent
$csc=(Get-Command csc.exe -ErrorAction SilentlyContinue).Source
if(!$csc) {
    $vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $csc=& $vswhere -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
if(!$csc){throw "Roslyn csc.exe not found"}
$out=Join-Path ([IO.Path]::GetTempPath()) ("VerifySpace-"+[Guid]::NewGuid().ToString("N")+".exe")
Push-Location (Join-Path $sapr 'ReinforcementCalculation')
try {
    $files=@('..\SlabArmCalculation\SlabAssembly.cs','..\SlabArmCalculation\SlabFeSolver.cs','..\SlabArmCalculation\SlabLineLoad.cs','..\SlabArmCalculation\PlateLiraExport.cs','..\SlabArmCalculation\SlabArmModels.cs','..\SlabArmCalculation\PlateRebarLayout.cs','..\RebarAnchorage\RebarAnchorageCalculator.cs','PlateGrid.cs','OpeningFit.cs','PlateSection.cs','LoadReference.cs')
    & $csc /nologo /langversion:7.3 /optimize+ /nowarn:0649 "/out:$out" @files '..\SlabArmCalculation\SlabDiaphragm.cs' '..\SlabArmCalculation\PlateRegions.cs' "$var\VariatorEngine.cs" "$var\VariatorStages.cs" "$var\VariatorSpace.cs" "$PSScriptRoot\VariatorSpaceChecks.cs"
    if($LASTEXITCODE){throw "Build failed"}
    & $out
    if($LASTEXITCODE){throw "Checks failed"}
}
finally {
    Pop-Location
    if(Test-Path -LiteralPath $out){Remove-Item -LiteralPath $out}
}
