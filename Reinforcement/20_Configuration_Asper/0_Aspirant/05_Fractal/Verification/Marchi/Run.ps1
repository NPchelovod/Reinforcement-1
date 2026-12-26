param(
    [ValidateSet('Series','Extra','Check','Seed')][string]$Mode='Series',
    [string]$Core,
    [string]$Python='python',
    [string]$InputFolder,
    [string]$Results
)
# No modifications of existing cases or project files. Run each search in a new folder.
$ErrorActionPreference='Stop'
if(!$Core){
    foreach($path in @("$PSScriptRoot\..\..\core","$PSScriptRoot\..\..")){
        if(Test-Path -LiteralPath "$path\29_AspHybridGraph.cs"){$Core=$path;break}
    }
}
if(!$Core){throw 'Use -Core with the 05_Fractal source directory'}
$Core=(Resolve-Path -LiteralPath $Core).Path
if(!$InputFolder -and (Test-Path -LiteralPath "$PSScriptRoot\..\..\data\MR_10_3_1_24000_H.bars")){
    $InputFolder="$PSScriptRoot\..\..\data"
}
if($InputFolder){$InputFolder=(Resolve-Path -LiteralPath $InputFolder).Path}
if($Mode -eq 'Check' -and !$Results){throw 'Use -Results with a saved series directory'}
if($Results){$Results=(Resolve-Path -LiteralPath $Results).Path}
$work=Join-Path ([IO.Path]::GetTempPath()) ('Marchi-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Write-Output "Work folder $work"
Push-Location -LiteralPath $work
try {
    & "$PSScriptRoot\Compile.ps1" -Core $Core
    $cases="$PSScriptRoot\models.txt"
    if($Mode -eq 'Seed' -or (!$InputFolder -and $Mode -ne 'Check')){
        & ./MarchiSeed.exe $cases | Tee-Object -FilePath seed.csv
        if($LASTEXITCODE -ne 0 -or (Import-Csv seed.csv -Delimiter ';' | Where-Object checks -ne 'True')){throw 'Seeding failed'}
        $InputFolder=$work
        if($Mode -eq 'Seed'){return}
    }
    function Confirm-MarchiCases([string]$Folder,[string]$File){
        & ./MarchiSeed.exe $cases $Folder | Tee-Object -FilePath $File
        if($LASTEXITCODE -ne 0){throw 'Recheck failed'}
        $checked=@(Import-Csv $File -Delimiter ';')
        $saved=@(Import-Csv "$Folder\summary.csv" -Delimiter ';')
        if(!$checked.Count -or $checked.Count -ne $saved.Count -or (Compare-Object $saved.id $checked.id) -or ($checked|Where-Object verified -ne 'True')){throw 'Missing or invalid calculation'}
    }
    if($Mode -eq 'Check'){
        Confirm-MarchiCases $Results 'checked.csv'
    }elseif($Mode -eq 'Series'){
        & $Python "$PSScriptRoot\marchi.py" $InputFolder results --budget 128 --seeds 4253 12172 20091 28010 35929
        if($LASTEXITCODE -ne 0){throw 'Search failed'}
        Confirm-MarchiCases 'results' 'series-check.csv'
    }else{
        & $Python "$PSScriptRoot\marchi.py" $InputFolder long --budget 512 --seeds 35929 --cases MR10 --modes flat tree
        if($LASTEXITCODE -ne 0){throw 'Long search failed'}
        Confirm-MarchiCases 'long' 'long-check.csv'
        & $Python "$PSScriptRoot\marchi.py" $InputFolder roof --budget 128 --seeds 35929 --cases MR10 --modes roof-flat roof-tree
        if($LASTEXITCODE -ne 0){throw 'Roof search failed'}
        Confirm-MarchiCases 'roof' 'roof-check.csv'
    }
} finally { Pop-Location }
