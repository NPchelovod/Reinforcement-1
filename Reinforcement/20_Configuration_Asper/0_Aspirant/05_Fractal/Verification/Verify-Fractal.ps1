param([string]$Compiler, [string]$LiraSamplePath)
$ErrorActionPreference = 'Stop'
if (!$Compiler) {
    $programFiles = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $vswhere = Join-Path $programFiles 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $Compiler = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    }
}
if (!$Compiler -or !(Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw 'Укажите путь к компилятору Visual Studio параметром -Compiler.'
}

$core = Split-Path -Parent $PSScriptRoot
$sources = '01_FractalGeometry.cs','02_FractalModel.cs','03_FractalElement.cs','04_FractalSolver.cs','05_FractalGridBuilder.cs','06_AspFractalSettings.cs','16_AspLiraExport.cs','18_AspTrussSolver.cs','19_AspTrussOptimization.cs','20_AspExhaustiveTruss.cs','21_AspTrussMethods.cs','22_AspNeighborhoodTruss.cs','23_AspContinuousTruss.cs','24_AspLimitedMemoryBfgs.cs','26_AspAlternatePaths.cs' |
    ForEach-Object { Join-Path $core $_ }
$test = Join-Path $PSScriptRoot 'FractalVerification.cs'
$output = Join-Path ([IO.Path]::GetTempPath()) ("FractalVerification-" + [guid]::NewGuid().ToString('N') + ".exe")
try {
    & $Compiler /nologo /langversion:7.3 /utf8output "/out:$output" $test @sources
    if ($LASTEXITCODE -ne 0) { throw 'Ошибка компиляции проверок фрактальной схемы.' }
    if ($LiraSamplePath) { & $output $LiraSamplePath } else { & $output }
    if ($LASTEXITCODE -ne 0) { throw 'Не пройдена проверка фрактальной схемы.' }
}
finally {
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Force }
}
