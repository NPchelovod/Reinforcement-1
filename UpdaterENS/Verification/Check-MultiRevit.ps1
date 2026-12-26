# Run from Developer PowerShell for VS. Uses private host processes and a temporary installation.
param([string]$Compiler = "csc.exe", [string]$Output = $env:TEMP)
$ErrorActionPreference = 'Stop'
$id = [Guid]::NewGuid().ToString('N').Substring(0,10)
$run = Join-Path $Output "ENS-test-$id"
$hostName = "Ens$id"
$watcher = "$run\Check.exe"
[IO.Directory]::CreateDirectory($run) | Out-Null
$code = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot) 'Program.cs'))
function Replace-TestPart([string]$before, [string]$after) {
    if (!$script:code.Contains($before)) { throw "Update the verification fixture for $before" }
    $script:code = $script:code.Replace($before, $after)
}
# No real Revit, production mutex, certificate handling, remote folders or user logs.
Replace-TestPart 'new RevitProcesses("Revit")' ('new RevitProcesses("' + $hostName + '")')
Replace-TestPart 'UpdaterENS_SingleInstance_7E1B4F6A' $hostName
Replace-TestPart 'if (Directory.Exists(certSourceDir)) EnsureCertificate(certSourceDir, logFile);' 'GC.KeepAlive(certSourceDir);'
Replace-TestPart 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)' 'Environment.CurrentDirectory'
Replace-TestPart 'base.OnShown(e);' 'base.OnShown(e); File.AppendAllText("shown", "1");'
Replace-TestPart 'TopMost = true;' 'Opacity = 0; ShowInTaskbar = false;'
Replace-TestPart 'Hosts.WaitUntilClosed();' 'File.WriteAllText("ready", ""); Hosts.WaitUntilClosed();'
Replace-TestPart 'var check = Task.Run(() => IsUpdateNeeded(args));' 'var check = Task.Run(() => { if (File.Exists("slow")) Thread.Sleep(1800); return IsUpdateNeeded(args); });'
Replace-TestPart 'var dllFiles = new List<string>();' 'File.WriteAllText("staged",""); while(File.Exists("hold")) Thread.Sleep(10); var dllFiles = new List<string>();'
[IO.File]::WriteAllText("$run\Check.cs", $code)
[IO.File]::WriteAllText("$run\Host.cs", 'class Host {static void Main(string[] a){using(var ev=System.Threading.EventWaitHandle.OpenExisting(a[0]))ev.WaitOne(30000);}}')
& $Compiler /nologo /langversion:7.3 /out:"$run\$hostName.exe" "$run\Host.cs"
if ($LASTEXITCODE) { throw "Host compilation failed" }
& $Compiler /nologo /langversion:7.3 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Runtime.Serialization.dll /out:$watcher "$run\Check.cs"
if ($LASTEXITCODE) { throw "Compilation failed" }
function Start-Fixture([string]$exe,[string]$arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($exe,$arguments)
    $info.WorkingDirectory = $case
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.EnvironmentVariables['UPDATERENS_BACKUP_ROOT'] = "$case\backups"
    $child = [Diagnostics.Process]::Start($info)
    $child.BeginOutputReadLine()
    $children.Add($child)
    return $child
}
function Start-HostFixture([string]$suffix) {
    $name = "$hostName-$suffix"
    $signal = [Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$name)
    $signals.Add($signal)
    $child = Start-Fixture "$run\$hostName.exe" $name
    return @{ Process=$child; Signal=$signal }
}
function Wait-File([string]$name) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (![IO.File]::Exists("$case\$name")) {
        if ($watch.ElapsedMilliseconds -gt 6000) { throw "Timed out waiting for $name in $case" }
        Start-Sleep -Milliseconds 10
    }
}
function Assert-Quiet {
    Start-Sleep -Milliseconds 350
    if ($observer.HasExited -or [IO.File]::Exists("$case\shown") -or [IO.File]::Exists("$case\log.txt")) {
        throw "Unexpected exit, dialog or file operation in $case"
    }
}
foreach ($scenario in 'first','second','simultaneous','third','current','slow','reopen','legacy','alternate','recovery') {
    $case = Join-Path $run $scenario
    $children = [Collections.Generic.List[Diagnostics.Process]]::new()
    $signals = [Collections.Generic.List[Threading.EventWaitHandle]]::new()
    try {
        [IO.Directory]::CreateDirectory("$case\src") | Out-Null
        [IO.Directory]::CreateDirectory("$case\dst") | Out-Null
        $dll = "$case\dst\Reinforcement.dll"
        [IO.File]::WriteAllText("$case\src\Reinforcement.dll","new")
        [IO.File]::WriteAllText($dll,"old")
        [IO.File]::SetLastWriteTimeUtc($dll,[DateTime]::UtcNow.AddDays(-1))
        if ($scenario -eq 'current') { [IO.File]::Copy("$case\src\Reinforcement.dll",$dll,$true) }
        if ($scenario -eq 'slow') { [IO.File]::WriteAllText("$case\slow","") }
        if ($scenario -eq 'reopen') { [IO.File]::WriteAllText("$case\hold","") }
        $a = Start-HostFixture 'A'
        $cmd = "$($a.Process.Id) src unused dst reserve log.txt 0 src unused unused unused"
        if ($scenario -eq 'legacy') { $cmd = "$($a.Process.Id) src dst reserve log.txt" }
        if ($scenario -eq 'alternate') { $cmd = "$($a.Process.Id) unused unused dst reserve log.txt 0 unused unused src unused" }
        if ($scenario -eq 'recovery') { [IO.File]::Move("$case\src\Reinforcement.dll","$case\incoming.dll") }
        $observer = Start-Fixture $watcher $cmd
        Wait-File 'ready'
        $b = Start-HostFixture 'B'
        if ($scenario -eq 'second') { $a,$b = $b,$a }
        if ($scenario -eq 'first') {
            $duplicate = Start-Fixture $watcher $cmd
            if (!$duplicate.WaitForExit(3000)) { throw "Duplicate watcher" }
        }
        $null = $a.Signal.Set()
        if ($scenario -ne 'simultaneous') {
            if (!$a.Process.WaitForExit(3000)) { throw "First process did not exit" }
            Assert-Quiet
        }
        if ($scenario -eq 'third') {
            $third = Start-HostFixture 'C'
            $null = $b.Signal.Set()
            $b = $third
            Assert-Quiet
        }
        $t = [Diagnostics.Stopwatch]::StartNew()
        $null = $b.Signal.Set()
        if ($scenario -ne 'current') {
            Wait-File 'shown'
            $ms = $t.ElapsedMilliseconds
            if ($ms -ge 1500) { throw "Slow first window $ms ms" }
        }
        if ($scenario -eq 'recovery') {
            $newHost = Start-HostFixture 'E'
            [IO.File]::Move("$case\incoming.dll","$case\src\Reinforcement.dll")
            Start-Sleep -Milliseconds 1700
            if ([IO.File]::ReadAllText($dll) -ne 'old' -or $observer.HasExited) { throw "Retry bypassed waiting" }
            $null = $newHost.Signal.Set()
        }
        if ($scenario -eq 'reopen') {
            Wait-File 'staged'
            $newHost = Start-HostFixture 'D'
            [IO.File]::Delete("$case\hold")
            Start-Sleep -Milliseconds 600
            if ([IO.File]::ReadAllText($dll) -ne 'old' -or $observer.HasExited) { throw "Unsafe replacement" }
            $null = $newHost.Signal.Set()
        }
        if (!$observer.WaitForExit(10000) -or $observer.ExitCode -ne 0) { throw "Watcher failed in $case" }
        if ($scenario -eq 'current') {
            if ([IO.File]::Exists("$case\shown") -or [IO.File]::Exists("$case\log.txt")) { throw "Redundant UI" }
            "OK $scenario - silent"
        } else {
            $expected = if ($scenario -in 'reopen','recovery') { '11' } else { '1' }
            if ([IO.File]::ReadAllText("$case\shown") -ne $expected -or [IO.File]::ReadAllText($dll) -ne "new") { throw "Bad update in $case" }
            if ((Get-ChildItem "$case\backups" -Recurse -File -Filter Reinforcement.dll).Count -ne 1) { throw "Backup missing" }
            "OK $scenario - first window in $ms ms"
        }
    } finally {
        foreach ($signal in $signals) { $null = $signal.Set(); $signal.Dispose() }
        foreach ($child in $children) {
            if (!$child.WaitForExit(500)) { $child.Kill(); $child.WaitForExit() }
            $child.Dispose()
        }
    }
}
"Test logs: $run"
