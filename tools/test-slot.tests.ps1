<#
Tests of test-slot.ps1, with trivial child commands and a private slot folder
(real test runs on the machine are neither blocked nor counted).

  pwsh -NoProfile -File tools/test-slot.tests.ps1

Takes about half a minute. Windows only. Keep this file ASCII.
#>

$ErrorActionPreference = 'Stop'

$wrapper = Join-Path $PSScriptRoot 'test-slot.ps1'
$bashWrapper = Join-Path $PSScriptRoot 'test-slot.sh'
$shell = (Get-Process -Id $PID).Path
$work = Join-Path ([IO.Path]::GetTempPath()) "test-slot-tests-$PID"
[void][IO.Directory]::CreateDirectory($work)
$env:MAJIK_TEST_SLOT_DIR = Join-Path $work 'slots'
$env:MAJIK_TEST_SLOTS = $null
$env:MAJIK_TEST_SLOT_HELD = $null

# Holds until told to let go (or 90 s, so a failed test leaves nothing behind).
$holdScript = Join-Path $work 'hold.ps1'
Set-Content $holdScript @'
param($Dir, $Name)
Set-Content (Join-Path $Dir "$Name.started") x
$end = (Get-Date).AddSeconds(90)
while (-not (Test-Path (Join-Path $Dir "$Name.release")) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 100 }
'@

# Prints the arguments its process received, writes to stderr, exits 7.
$emitScript = Join-Path $work 'emit.ps1'
Set-Content $emitScript @'
$all = [Environment]::GetCommandLineArgs()
$start = [array]::IndexOf($all, '-File') + 2
$all | Select-Object -Skip $start | ForEach-Object { "arg<$_>" }
[Console]::Error.WriteLine('to-stderr')
exit 7
'@

$started = New-Object Collections.Generic.List[object]
$script:failures = 0

function Assert([bool] $Condition, [string] $What) {
    if ($Condition) { Write-Host "  ok    $What" }
    else { Write-Host "  FAIL  $What"; $script:failures++ }
}

function Wait-Until([scriptblock] $Condition, [int] $Seconds = 30) {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

# Starts a wrapper around hold.ps1 in the background.
function Start-Holder([string] $Name, [string[]] $Options = @()) {
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"") + $Options +
        @('--', "`"$shell`"", '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$holdScript`"", "`"$work`"", $Name)
    $process = Start-Process $shell -ArgumentList $arguments -PassThru -NoNewWindow `
        -RedirectStandardError (Join-Path $work "$Name.err") -RedirectStandardOutput (Join-Path $work "$Name.out")
    $null = $process.Handle
    $started.Add($process)
    return $process
}

function Test-Running([string] $Name) { Test-Path (Join-Path $work "$Name.started") }
function Release([string] $Name) { Set-Content (Join-Path $work "$Name.release") x }
function Get-Waiting([string] $Name) {
    $path = Join-Path $work "$Name.err"
    if (Test-Path $path) { @(Get-Content $path | Where-Object { $_ -like 'test-slot: waiting*' }) } else { @() }
}

try {
    $env:MAJIK_TEST_SLOTS = '2'   # the cases below are written for two slots, whatever the default
    Write-Host 'Three runs, two slots'
    $a = Start-Holder 'a'
    $b = Start-Holder 'b'
    Assert (Wait-Until { (Test-Running 'a') -and (Test-Running 'b') }) 'the first two run'
    $c = Start-Holder 'c'
    Assert (Wait-Until { (Get-Waiting 'c').Count -gt 0 }) 'the third says it is waiting'
    Start-Sleep -Seconds 4
    Assert (-not (Test-Running 'c')) 'the third does not run while both slots are held'
    $lines = @(Get-Waiting 'c')
    Assert ($lines.Count -eq 1) 'one waiting line after several polls'
    Assert ($lines[0] -match "pid $($a.Id) since \d\d:\d\d:\d\d" -and $lines[0] -match "pid $($b.Id) since") `
        'the line names both holders and since when'

    Write-Host 'A killed holder frees its slot'
    & taskkill /T /F /PID $a.Id | Out-Null
    Assert (Wait-Until { Test-Running 'c' } 15) 'the third runs after one holder and its command are killed'

    Write-Host 'A killed wrapper whose command still runs'
    $d = Start-Holder 'd'
    Assert (Wait-Until { (Get-Waiting 'd').Count -gt 0 }) 'a fourth waits'
    Stop-Process -Id $b.Id -Force
    Start-Sleep -Seconds 4
    Assert (-not (Test-Running 'd')) 'the slot stays busy while the orphaned command runs'
    Release 'b'
    Assert (Wait-Until { Test-Running 'd' } 15) 'the slot frees when that command ends'

    Release 'c'
    Release 'd'
    Assert ($c.WaitForExit(30000) -and $d.WaitForExit(30000) -and $c.ExitCode -eq 0 -and $d.ExitCode -eq 0) `
        'the waiters finish with exit code 0'

    Write-Host 'Slot count'
    $env:MAJIK_TEST_SLOTS = '1'
    $e = Start-Holder 'e'
    Assert (Wait-Until { Test-Running 'e' }) 'MAJIK_TEST_SLOTS=1: one runs'
    $f = Start-Holder 'f'
    Assert ((Wait-Until { (Get-Waiting 'f').Count -gt 0 }) -and -not (Test-Running 'f')) 'MAJIK_TEST_SLOTS=1: a second waits'
    $g = Start-Holder 'g' @('-Slots', '2')
    Assert (Wait-Until { Test-Running 'g' }) '-Slots 2 overrides the variable'

    Write-Host 'Missing command'
    # Windows PowerShell 5.1 makes redirected native stderr an error; expected from here on.
    $ErrorActionPreference = 'Continue'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $shell -NoProfile -ExecutionPolicy Bypass -File $wrapper -- no-such-command-4541 2>$null
    Assert ($LASTEXITCODE -eq 127 -and $watch.Elapsed.TotalSeconds -lt 20) 'fails at once with 127, without waiting for a slot'
    Release 'e'; Release 'f'; Release 'g'
    Assert ($e.WaitForExit(30000) -and $f.WaitForExit(30000) -and $g.WaitForExit(30000)) 'all three finish'
    $env:MAJIK_TEST_SLOTS = $null

    Write-Host 'Pass-through, started with -File'
    $given = @('-p:Foo=bar', '-v:q', '-c', 'Release', '--filter', 'A~b|C=d', 'with space', '--', '-s')
    $expected = ($given | ForEach-Object { "arg<$_>" }) -join "`n"
    $out = & $shell -NoProfile -ExecutionPolicy Bypass -File $wrapper -Slots 1 -- $shell -NoProfile -ExecutionPolicy Bypass -File $emitScript @given 2>$null
    $code = $LASTEXITCODE
    Assert ($code -eq 7) "exit code passes through (got $code)"
    Assert (($out -join "`n") -ceq $expected) "arguments and stdout pass through unchanged: $($out -join ' ')"
    # The raw streams, without this shell's redirection in between.
    $streams = Start-Process $shell -PassThru -NoNewWindow -Wait `
        -RedirectStandardOutput (Join-Path $work 'streams.out') -RedirectStandardError (Join-Path $work 'streams.err') `
        -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"", '--',
            "`"$shell`"", '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$emitScript`"", 'x')
    Assert ((Get-Content (Join-Path $work 'streams.out') -Raw).Trim() -ceq 'arg<x>') 'stdout is the command''s alone'
    Assert ((Get-Content (Join-Path $work 'streams.err') -Raw).Trim() -ceq 'to-stderr') 'stderr is the command''s alone'

    Write-Host 'Pass-through, called from a PowerShell session'
    $out = & $wrapper -- $shell -NoProfile -ExecutionPolicy Bypass -File $emitScript -p:Foo=bar -v:q -c Release --filter 'A~b|C=d' 'with space' -- -s 2>$null
    $code = $LASTEXITCODE
    Assert ($code -eq 7) "exit code passes through (got $code)"
    Assert (($out -join "`n") -ceq $expected) "arguments and stdout pass through unchanged: $($out -join ' ')"
    Assert (-not $env:MAJIK_TEST_SLOT_HELD) 'the session is left as it was'
    Assert (@(Get-ChildItem $env:MAJIK_TEST_SLOT_DIR | Where-Object Length -gt 0).Count -le 1) `
        'a released slot is left empty (only the killed holder''s record may remain)'

    Write-Host 'A .ps1 command'
    $paramScript = Join-Path $work 'param.ps1'
    Set-Content $paramScript 'param($Filter) "filter=$Filter"; exit 5'
    $out = & $wrapper -- $paramScript -Filter abc
    Assert ($LASTEXITCODE -eq 5 -and $out -eq 'filter=abc') 'its parameters bind by name and its exit code passes through'

    Write-Host 'Wrapper inside wrapper, one slot'
    $nested = Start-Process $shell -PassThru -NoNewWindow -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"", '-Slots', '1', '--',
        "`"$shell`"", '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"", '-Slots', '1', '--',
        'cmd', '/c', 'exit 3')
    $null = $nested.Handle
    $started.Add($nested)
    Assert ($nested.WaitForExit(30000) -and $nested.ExitCode -eq 3) 'the inner one uses the outer slot instead of waiting'

    Write-Host 'A leftover record whose id now belongs to someone else'
    # A process that starts a long-lived one and exits, as the parents of
    # explorer.exe do; the record is a day older than that child.
    $spawnScript = Join-Path $work 'spawn.ps1'
    Set-Content $spawnScript @'
param($Dir)
$child = Start-Process (Get-Process -Id $PID).Path -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile -Command Start-Sleep 90'
Set-Content (Join-Path $Dir 'unrelated.pid') $child.Id
'@
    $parent = Start-Process $shell -PassThru -NoNewWindow -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$spawnScript`"", "`"$work`"")
    $null = $parent.Handle
    $parent.WaitForExit()
    $unrelated = Get-Process -Id ([int](Get-Content (Join-Path $work 'unrelated.pid')))
    $started.Add($unrelated)
    $env:MAJIK_TEST_SLOT_DIR = Join-Path $work 'leftover'
    [void][IO.Directory]::CreateDirectory($env:MAJIK_TEST_SLOT_DIR)
    Set-Content (Join-Path $env:MAJIK_TEST_SLOT_DIR 'slot-1.lock') (@{
        pid = $parent.Id; since = [DateTime]::UtcNow.AddDays(-1).Ticks; cwd = 'x'; command = 'x'
    } | ConvertTo-Json -Compress)
    $h = Start-Holder 'h' @('-Slots', '1')
    Assert (Wait-Until { Test-Running 'h' } 20) 'it does not keep the slot busy'
    Release 'h'
    $null = $h.WaitForExit(30000)
    Stop-Process -Id $unrelated.Id -Force

    Write-Host 'Another runspace of this process holds a slot'
    $readScript = Join-Path $work 'read-slot.ps1'
    Set-Content $readScript @'
$stream = [IO.File]::Open((Join-Path $env:MAJIK_TEST_SLOT_DIR 'slot-1.lock'), 'Open', 'Read', 'ReadWrite')
(New-Object IO.StreamReader($stream)).ReadToEnd().Length -gt 0
'@
    $env:MAJIK_TEST_SLOT_DIR = Join-Path $work 'runspace'
    $env:MAJIK_TEST_SLOT_HELD = "$PID"
    $out = & $wrapper -- $readScript
    Assert ("$out" -eq 'True') 'the wrapper takes a slot of its own'
    $env:MAJIK_TEST_SLOT_HELD = $null

    Write-Host 'Ctrl+C'
    # Sends a real Ctrl+C to the console of another process.
    $interruptScript = Join-Path $work 'interrupt.ps1'
    Set-Content $interruptScript @'
param([int] $Id)
Add-Type -Namespace Win32 -Name Console4541 -MemberDefinition @"
[DllImport("kernel32.dll")] public static extern bool FreeConsole();
[DllImport("kernel32.dll")] public static extern bool AttachConsole(uint id);
[DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(System.IntPtr handler, bool add);
[DllImport("kernel32.dll")] public static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint group);
"@
[void][Win32.Console4541]::FreeConsole()
[void][Win32.Console4541]::AttachConsole($Id)
[void][Win32.Console4541]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
[void][Win32.Console4541]::GenerateConsoleCtrlEvent(0, 0)
Start-Sleep -Seconds 1
'@
    # Each in a console of its own, so the Ctrl+C does not reach this one.
    function Start-InConsole([string] $Name) {
        $process = Start-Process $shell -PassThru -WindowStyle Hidden -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"", '-Slots', '1', '--',
            "`"$shell`"", '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$holdScript`"", "`"$work`"", $Name)
        $null = $process.Handle
        $started.Add($process)
        return $process
    }
    function Send-CtrlC($Process) {
        Start-Process $shell -Wait -WindowStyle Hidden -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$interruptScript`"", $Process.Id)
    }
    $env:MAJIK_TEST_SLOT_DIR = Join-Path $work 'ctrlc'
    $i = Start-InConsole 'i'
    Assert (Wait-Until { Test-Running 'i' }) 'one runs'
    $j = Start-InConsole 'j'
    Start-Sleep -Seconds 4
    Send-CtrlC $j
    Assert ($j.WaitForExit(30000) -and $j.ExitCode -eq 130 -and -not (Test-Running 'j')) 'while waiting: 130, never ran'
    Send-CtrlC $i
    Assert ($i.WaitForExit(30000) -and $i.ExitCode -eq 130) 'while running: 130'
    $k = Start-Holder 'k' @('-Slots', '1')
    Assert (Wait-Until { Test-Running 'k' } 20) 'the slot is free again'
    Release 'k'
    $null = $k.WaitForExit(30000)
    $env:MAJIK_TEST_SLOT_DIR = Join-Path $work 'slots'

    Write-Host 'Git Bash'
    # <Git>\mingw64\libexec\git-core -> <Git>\bin\bash.exe (the bash on PATH may be WSL's)
    $gitBash = Join-Path ([IO.Path]::GetFullPath((Join-Path (& git --exec-path) '..\..\..'))) 'bin\bash.exe'
    if (Test-Path $gitBash) {
        $out = & $gitBash $bashWrapper -Slots 1 -- $shell -NoProfile -ExecutionPolicy Bypass -File $emitScript @given 2>$null
        $code = $LASTEXITCODE
        Assert ($code -eq 7) "exit code passes through (got $code)"
        Assert (($out -join "`n") -ceq $expected) "arguments and stdout pass through unchanged: $($out -join ' ')"

        # --guards, with a stand-in for dotnet that records each call and exits as told.
        $stub = Join-Path $work 'stub'
        $calls = Join-Path $stub 'calls.txt'
        New-Item -ItemType Directory $stub | Out-Null
        Set-Content (Join-Path $stub 'dotnet.cmd') "@echo %2>>`"$calls`"", '@exit /b %STUB_EXIT%'
        $path = $env:PATH
        $env:PATH = "$stub;$path"
        try {
            $projects = @(Get-ChildItem (Join-Path $PSScriptRoot '..\*\*.csproj') |
                Where-Object { $_.Directory.Name.Split('.') -contains 'Tests' }).Count
            # What each project's run exits with; what --guards must exit with, after how many runs.
            foreach ($case in @(@(0, 0, $projects), @(1, 1, $projects), @(130, 130, 1))) {
                $env:STUB_EXIT = $case[0]
                Remove-Item $calls -ErrorAction SilentlyContinue
                $null = & $gitBash $bashWrapper --guards --no-build 2>&1
                $code = $LASTEXITCODE
                $ran = @(Get-Content $calls -ErrorAction SilentlyContinue).Count
                Assert ($code -eq $case[1] -and $ran -eq $case[2]) "--guards when runs exit $($case[0]): exit $code after $ran of $projects projects"
            }
        } finally {
            $env:PATH = $path
            $env:STUB_EXIT = $null
        }
    } else {
        Assert $false "Git Bash not found at $gitBash"
    }
} finally {
    foreach ($process in $started) {
        if (-not $process.HasExited) { & taskkill /T /F /PID $process.Id 2>$null | Out-Null }
    }
    foreach ($name in 'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k') { Release $name }
    Start-Sleep -Seconds 1
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    $env:MAJIK_TEST_SLOT_DIR = $null
}

if ($script:failures) { Write-Host "$($script:failures) failed"; exit 1 }
Write-Host 'all passed'
exit 0
