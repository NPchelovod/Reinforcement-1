param(
 [ValidateSet("Solve","Series","Verify")][string]$Mode="Solve",
 [string[]]$Cases=@("H1"),
 [string]$Python="python",
 [string]$Core="",
 [string]$Results="",
 [ValidateRange(0,2147483647)][int]$Seed=4253,
 [switch]$SplitBudget,
 [switch]$KeepSingle
)
$ErrorActionPreference="Stop"
$env:PYTHONUTF8="1"
if(!$Core) {
 $Core=Join-Path $PSScriptRoot "..\core"
 if(!(Test-Path -LiteralPath $Core)){$Core=Join-Path $PSScriptRoot "..\.."}
}
$Core=(Resolve-Path -LiteralPath $Core).Path
$work=Join-Path ([IO.Path]::GetTempPath()) ("AGO-Multi-"+[guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work|Out-Null
Write-Output "Work $work"
function Confirm-Calculation {if($LASTEXITCODE -ne 0){throw "Calculation failed ($LASTEXITCODE)"}}
function Test-ResultSet([string]$inputFile,[string]$folder) {
 & .\Trial.exe $inputFile $folder | Set-Content "$folder\check.csv" -Encoding utf8
 Confirm-Calculation
 & $Python -c "from report import audit;import sys;audit(sys.argv[1])" $folder
 Confirm-Calculation
}
function Initialize-SolverFolder([string]$target) {
 New-Item -ItemType Directory -Path $target |Out-Null
 foreach($filter in @('*.cs','*.ps1','*.txt','*.py','*.add','*.keep')){
   Copy-Item "$PSScriptRoot\$filter" -Destination $target
 }
}
function Invoke-SeedSearch([string]$list) {
 & .\Trial.exe $list |Set-Content seeds.csv -Encoding utf8
 Confirm-Calculation
}
if($Mode -ne "Solve" -and ($SplitBudget -or $KeepSingle)){throw "Options require Solve mode"}
if($KeepSingle -and $SplitBudget){throw "KeepSingle requires full seed limits"}
if($Mode -eq "Verify"){
 if(!$Results){$Results=Join-Path $PSScriptRoot "..\experiments"}
 $Results=(Resolve-Path -LiteralPath $Results).Path
}
Push-Location $work
try {
 Initialize-SolverFolder "$work\run"
 Set-Location run
 & .\Compile.ps1 -Core $Core
 if($Mode -eq "Solve"){
   $jobs=Get-Content cases.txt
   $selected=@($jobs|Where-Object {($_ -split ' ')[0] -in $Cases})
   if(!$selected.Count -or $selected.Count -ne $Cases.Count){throw "Unknown or duplicate case. See cases.txt"}
   $lines=@($jobs[0])
   foreach($row in $selected){
     $a=$row -split ' '
     if($a[0] -eq "R5x5x0x0"){throw "Warmup only"}
     if($SplitBudget){$a[1]=[string][math]::Floor([double]$a[1]/3)}
     $lines+=($a -join ' ')
   }
   $lines | Set-Content solve.txt -Encoding ascii
   Invoke-SeedSearch "solve.txt"
   $branches=if($KeepSingle){"both"}else{"multi"}
   & $Python multi.py solution --seeds $Seed --mode $branches
   Confirm-Calculation
   Test-ResultSet "solve.txt" "solution"
   if($KeepSingle){
     & $Python choose.py solution
     Confirm-Calculation
   }
   Write-Output "OK $work\run\solution"
 } else {
   Initialize-SolverFolder "$work\tight"
   Copy-Item .\Trial.exe -Destination ..\tight
   if($Mode -eq "Series"){
     Invoke-SeedSearch "cases.txt"
     & $Python series.py
     Confirm-Calculation
     Set-Location ..\tight
     Invoke-SeedSearch "tight.txt"
     & $Python multi.py results --mode multi
     Confirm-Calculation
   } else {
     foreach($part in @("run","tight")){
       foreach($filter in @("*.bars","*.nodes","*.cat","*.optional","seeds.csv")){
         Copy-Item "$Results\$part\$filter" -Destination "$work\$part"
       }
     }
     foreach($item in @("main","repeat","roof")){
       Copy-Item -LiteralPath "$Results\run\$item" -Destination . -Recurse
       Test-ResultSet "cases.txt" $item
     }
     Set-Location ..\tight
     Copy-Item -LiteralPath "$Results\tight\results" -Destination . -Recurse
   }
   Test-ResultSet "tight.txt" "results"
   Set-Location $work
   & $Python run\report.py
   Confirm-Calculation
   & $Python run\choose.py run\main run\repeat run\roof
   Confirm-Calculation
   & $Python run\critical.py
   Confirm-Calculation
   Write-Output "OK $work"
 }
} finally {Pop-Location}
