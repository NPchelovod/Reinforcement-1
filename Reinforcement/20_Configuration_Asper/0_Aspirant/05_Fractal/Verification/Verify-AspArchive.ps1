param([string]$Compiler, [string]$PackagesRoot)

$ErrorActionPreference = 'Stop'
if (!$Compiler) {
    $vswhere = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $Compiler = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\Roslyn\csc.exe' |
            Select-Object -First 1
    }
}
if (!$Compiler -or !(Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw 'Укажите путь к csc.exe параметром -Compiler.'
}
$core = Split-Path -Parent $PSScriptRoot
if (!$PackagesRoot) {
    $project = Get-Item -LiteralPath $core
    while ($project -and !(Test-Path -LiteralPath (Join-Path $project.FullName 'Reinforcement.csproj') -PathType Leaf)) {
        $project = $project.Parent
    }
    if (!$project -or !$project.Parent) {
        throw 'Не найден Reinforcement.csproj. Укажите папку пакетов параметром -PackagesRoot.'
    }
    $PackagesRoot = Join-Path $project.Parent.FullName 'packages'
}
$dependencies = @(
    (Join-Path $PackagesRoot 'Newtonsoft.Json.13.0.3\lib\net45\Newtonsoft.Json.dll'),
    (Join-Path $PackagesRoot 'ExcelDataReader.3.7.0\lib\net462\ExcelDataReader.dll')
)
$sources = @(
    '01_FractalGeometry.cs', '02_FractalModel.cs', '03_FractalElement.cs', '04_FractalSolver.cs',
    '05_FractalGridBuilder.cs', '06_AspFractalSettings.cs', '12_AspArchive.cs', '13_AspArchiveFiles.cs',
    '14_AspArchiveExcel.cs', '16_AspLiraExport.cs', '18_AspTrussSolver.cs'
) | ForEach-Object { Join-Path $core $_ }
$test = Join-Path $PSScriptRoot 'AspArchiveVerification.cs'
$folder = Join-Path ([IO.Path]::GetTempPath()) ("AspArchiveVerification-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($folder)
try {
    $output = Join-Path $folder 'AspArchiveVerification.exe'
    $references = $dependencies | ForEach-Object {
        Copy-Item -LiteralPath $_ -Destination $folder
        "/reference:$_"
    }
    & $Compiler /nologo /langversion:7.3 /utf8output "/out:$output" /reference:System.IO.Compression.dll @references $test @sources
    if ($LASTEXITCODE -ne 0) { throw 'Ошибка компиляции проверок архива.' }
    & $output $folder
    if ($LASTEXITCODE -ne 0) { throw 'Проверка архива не пройдена.' }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $folder).Path
    if ($resolved -eq $folder) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
