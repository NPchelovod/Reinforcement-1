param([string[]]$Cases=@('R6x6x0x0','R10x15x1x1','R10x15x2x0','H1','H6','XMR_6_3_1_24000'),[switch]$SplitBudget,[ValidateRange(0,2147483647)][int]$TotalCalls=0,[string]$OutputRoot=[IO.Path]::GetTempPath())
# На временной копии используем построитель моделей и повторную проверку из архивного опыта.
$ErrorActionPreference='Stop'
$core=Split-Path $PSScriptRoot
$work=Join-Path $OutputRoot ("AGO-native-"+[guid]::NewGuid().ToString("N"))
New-Item -Path $work -ItemType Directory |Out-Null
Copy-Item "$PSScriptRoot\MultiStart\*" $work
Push-Location $work
try {
 $list=@(Get-Content cases.txt |Where-Object {($_ -split ' ')[0] -in $Cases})
 if($list.Count -ne $Cases.Count){throw 'Unknown or repeated case'}
 $list -replace ' 1 3$',' 1 2'|Set-Content native.txt -Encoding ascii
 $trial=Get-Content Trial.cs -Raw -Encoding UTF8
 $before='AspSolverKind.HybridGraph,AspSolverKind.AdaptiveGraph,AspSolverKind.Adjoint'
 $hook='var sw=Stopwatch.StartNew();'
 if(!$trial.Contains($before) -or !$trial.Contains($hook)){throw 'Trial.cs changed'}
 $setup=@'
  s.GeneratorCalls=method==AspSolverKind.MultiStart && SPLIT ? lim/3 : lim;
  s.RotateRoofGroups=tag.StartsWith("XMR");
  if(s.RotateRoofGroups){s.ExhaustiveRemoveOtherBars=true;s.RefinementBudget=128;}
  s.SolveLimit=GLOBAL_LIMIT;
  var sw=Stopwatch.StartNew();
'@
 $trial=$trial.Replace($before,'AspSolverKind.Multiscale,AspSolverKind.MultiStart').Replace($hook,$setup.Replace('GLOBAL_LIMIT', [string]$TotalCalls).Replace('SPLIT',$SplitBudget.IsPresent.ToString().ToLowerInvariant()))
 $trial=$trial.Replace('sw.Stop();','sw.Stop(); File.WriteAllText(tag+"_"+method+".log",run.Summary);')
 $trial=$trial.Replace('lim==0||run.SolverCalls<=lim','s.SolveLimit==0||run.SolverCalls<=s.SolveLimit')
 $trial=$trial.Replace('if(!run.Baseline.Converged){Console.WriteLine','if(!run.Baseline.Converged)throw new Exception("No solution "+tag); if(!run.Baseline.Converged){Console.WriteLine')
 $trial=$trial.Replace('case;limit;rep;', 'case;nominal_seed_limit;rep;')
 $trial.Replace('if(!pass) throw','if(s.RotateRoofGroups && m.Bars.Any(b=>b.Role==FBarRole.UpperChord && b.Disabled))throw new Exception("roof"); if(!pass) throw') |Set-Content Trial.cs -Encoding utf8
 & .\Compile.ps1 -Core $core
 & .\Trial.exe native.txt |Tee-Object -FilePath native.csv
 if($LASTEXITCODE -ne 0){throw 'Native solver check failed'}
}finally{Pop-Location; Write-Output "Work $work"}

