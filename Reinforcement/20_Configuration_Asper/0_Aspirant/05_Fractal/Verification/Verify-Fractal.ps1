param([string]$Compiler, [string]$LiraSamplePath, [switch]$CompareGraph, [switch]$CompareAdjoint, [switch]$CompareHybrid)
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
$sources = '01_FractalGeometry.cs','02_FractalModel.cs','03_FractalElement.cs','04_FractalSolver.cs','05_FractalGridBuilder.cs','06_AspFractalSettings.cs','16_AspLiraExport.cs','18_AspTrussSolver.cs','19_AspTrussOptimization.cs','20_AspExhaustiveTruss.cs','21_AspTrussMethods.cs','22_AspNeighborhoodTruss.cs','23_AspContinuousTruss.cs','24_AspLimitedMemoryBfgs.cs','26_AspAlternatePaths.cs','27_AspAdaptiveGraph.cs','28_AspAdjointTruss.cs','29_AspHybridGraph.cs','30_AspMultiscale.cs','31_AspNtp.cs' |
    ForEach-Object { Join-Path $core $_ }
$test = Join-Path $PSScriptRoot 'FractalVerification.cs'
$sources += Join-Path $PSScriptRoot 'MultiscaleVerification.cs'
$sources += Join-Path $PSScriptRoot 'GraphComparison.cs'
$sources += Join-Path $PSScriptRoot 'AdjointVerification.cs'
$sources += Join-Path $PSScriptRoot 'HybridVerification.cs'
if (($CompareGraph -and $CompareAdjoint) -or ($CompareHybrid -and ($CompareGraph -or $CompareAdjoint))) { throw 'Выберите один режим сравнения.' }
$entry = if ($CompareHybrid) { 'HybridVerification' } elseif ($CompareAdjoint) { 'Reinforcement.Aspirant.AspDiscreteTrussSearch' } elseif ($CompareGraph) { 'GraphComparison' } else { 'FractalVerification' }
$output = Join-Path ([IO.Path]::GetTempPath()) ("FractalVerification-" + [guid]::NewGuid().ToString('N') + ".exe")
try {
    $optimize = if ($CompareHybrid) { '/optimize+' } else { '/optimize-' }
    & $Compiler $optimize /nologo /langversion:7.3 /utf8output "/main:$entry" "/out:$output" $test @sources
    if ($LASTEXITCODE -ne 0) { throw 'Ошибка компиляции проверок фрактальной схемы.' }
    if ($LiraSamplePath) { & $output $LiraSamplePath } else { & $output }
    if ($LASTEXITCODE -ne 0) { throw 'Не пройдена проверка фрактальной схемы.' }
}
finally {
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Force }
}
