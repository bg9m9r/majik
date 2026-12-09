<#
Runs a command under a machine-wide limit on concurrent local test runs
(default 3). Since #4556 a testhost peaks at about 3 GB (Core.Tests); before it,
5-8 GB, and too many at once crashed the machine (Majik-Gaming-LLC/majik#4541). Measured
2026-12-07: 4 full suites at once add about 5 GB and finish 2.4x faster than in
sequence; 3 stays safe even for a checkout that predates #4556.

  tools/test-slot.ps1 -- dotnet test Majik.Core.Tests --no-build
  tools/test-slot.ps1 -Slots 1 -- dotnet test Majik.sln --no-build
  tools/test-slot.sh  -- dotnet test Majik.Core.Tests --no-build    (Git Bash)

Slot count: -Slots, else $env:MAJIK_TEST_SLOTS, else 3. Everyone on the machine
should use the same count. The command is a program or a .ps1 file. The wrapper
waits for a free slot (one line on stderr says who holds them), runs the
command, and passes its output and exit code through (130 if Ctrl+C stopped it).
A wrapped command that calls the wrapper again runs in the slot it already has.

A slot limits runs, not testhosts: "dotnet test" on a solution starts one per
test project at once, so give a solution-wide run -m:1.

A slot is a file the wrapper holds open for writing. Windows closes the handle
when the process ends, however it ends, so a killed or crashed wrapper cannot
leak a slot.

Nothing a run starts (testhost, Godot, ...) outlives it (#5244). The wrapper is
in a job object that Windows empties when the wrapper dies. When the command
ends or is interrupted, the wrapper ends what is left and only then frees the
slot. It also stops the run when the shell that called it dies, so do not detach
a run from its shell. The compiler server is left running; MSBuild nodes are not
reused inside a run. A slot left by a wrapper without a job object (an older
checkout) stays busy while its command runs.

Windows only. The slot files are in %ProgramData%\majik\test-slots;
$env:MAJIK_TEST_SLOT_DIR overrides that (for test-slot.tests.ps1).
Tests: tools/test-slot.tests.ps1. Keep this file ASCII (Windows PowerShell 5.1).
#>

# No param() block: PowerShell would bind the command's own options (-c, -s, -v)
# to this script's parameters.
$ErrorActionPreference = 'Stop'

function Stop-Usage([string] $Message, [int] $Code) {
    [Console]::Error.WriteLine("test-slot: $Message")
    exit $Code
}

# The arguments as the caller typed them. PowerShell splits "-p:Name=value" in
# two before a script sees it.
function Get-TypedArgument([object[]] $ScriptArgs) {
    # Started as "pwsh -File test-slot.ps1 ...": the process arguments are exact.
    $process = [Environment]::GetCommandLineArgs()
    for ($i = 1; $i -lt $process.Count; $i++) {
        if ($process[$i] -match '^-(c|co|com|comm|comma|comman|command|commandwithargs|cwa|e|ec|encodedcommand)$') { break }
        if ($process[$i] -notlike '*test-slot.ps1') { continue }
        $path = [IO.Path]::GetFullPath([IO.Path]::Combine([Environment]::CurrentDirectory, $process[$i]))
        if ($path -eq $PSCommandPath) {
            $script:ownsProcess = $true
            return $process | Select-Object -Skip ($i + 1)
        }
    }

    # Called from a PowerShell session: join the split halves again.
    for ($i = 0; $i -lt $ScriptArgs.Count; $i++) {
        $argument = @($ScriptArgs[$i]) -join ','
        if ($argument -match '^-[^:=\s]+:$' -and $i + 1 -lt $ScriptArgs.Count) {
            $i++
            $argument += @($ScriptArgs[$i]) -join ','
        }
        $argument
    }
}

# The job object of this run. The wrapper is in it, so everything it starts is.
function Enter-RunJob {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

public static class MajikTestSlotJob
{
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr security, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int kind, IntPtr buffer, int size, IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static readonly object Gate = new object();
    static IntPtr job;

    static void KillOnClose(bool on)
    {
        var limits = new ExtendedLimits();
        limits.LimitFlags = on ? 0x2000u : 0u;
        if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception();
    }

    public static void Enter()
    {
        job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (job == IntPtr.Zero) throw new Win32Exception();
        KillOnClose(true);
        if (!AssignProcessToJobObject(job, Process.GetCurrentProcess().Handle)) throw new Win32Exception();
    }

    // Ends the whole run, this process too, when the caller dies.
    public static void Watch(Process caller)
    {
        var thread = new Thread(() =>
        {
            caller.WaitForExit();
            lock (Gate)
            {
                if (job == IntPtr.Zero) return;
                try { Console.Error.WriteLine("test-slot: the caller (pid " + caller.Id + ") is gone; stopping the run"); }
                catch (Exception) { }
                TerminateJobObject(job, 130);
            }
        });
        thread.IsBackground = true;
        thread.Start();
    }

    public static int[] Members()
    {
        int size = 8 + 4096 * IntPtr.Size;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(job, 3, buffer, size, IntPtr.Zero)) throw new Win32Exception();
            var ids = new int[Marshal.ReadInt32(buffer, 4)];
            for (int i = 0; i < ids.Length; i++) ids[i] = (int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size);
            return ids;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static bool Contains(Process process)
    {
        bool result;
        return IsProcessInJob(process.Handle, job, out result) && result;
    }

    // What is still in the job from here on stays alive.
    public static void Leave()
    {
        lock (Gate)
        {
            KillOnClose(false);
            CloseHandle(job);
            job = IntPtr.Zero;
        }
    }
}
'@
    [MajikTestSlotJob]::Enter()
}

# The processes whose death stops the run: the parent, the shells above it, and
# the shell test-slot.sh names (Git Bash breaks the Windows parent chain).
function Watch-Caller {
    $ids = @()
    $child = Get-CimInstance Win32_Process -Filter "ProcessId=$PID"
    while ($child) {
        $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($child.ParentProcessId)"
        # Younger than its child: the id was reused.
        if (-not $parent -or $parent.CreationDate -gt $child.CreationDate) { break }
        if ($ids -and $parent.Name -notmatch '^(bash|sh|env|cmd|pwsh|powershell)\.exe$') { break }
        $ids += [int]$parent.ProcessId
        $child = $parent
    }
    if ($env:MAJIK_TEST_SLOT_CALLER) { $ids += [int]$env:MAJIK_TEST_SLOT_CALLER }
    $env:MAJIK_TEST_SLOT_CALLER = $null
    foreach ($id in $ids | Select-Object -Unique) {
        try {
            $process = [Diagnostics.Process]::GetProcessById($id)
            $null = $process.Handle
        } catch { continue }   # gone already, or not ours to watch
        [MajikTestSlotJob]::Watch($process)
    }
}

# Ends what the command left running, and returns only when it is gone. The
# compiler server and reusable MSBuild nodes are meant to outlive a run.
function Stop-RunLeftover {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $said = $false
    while ($true) {
        $ids = @([MajikTestSlotJob]::Members() | Where-Object { $_ -ne $PID })
        if (-not $ids) { return }
        $found = @(Get-CimInstance Win32_Process -Filter (($ids | ForEach-Object { "ProcessId=$_" }) -join ' OR '))
        $servers = @($found | Where-Object {
            $_.CommandLine -match 'VBCSCompiler\.(dll|exe)' -or
            ($_.CommandLine -match '[/-]nodemode:' -and $_.CommandLine -notmatch '[/-]nodereuse:false')
        } | ForEach-Object ProcessId)
        $left = @($found | Where-Object {
            $_.ProcessId -notin $servers -and
            -not ($_.Name -eq 'conhost.exe' -and ($_.ParentProcessId -eq $PID -or $_.ParentProcessId -in $servers))
        })
        $new = @([MajikTestSlotJob]::Members() | Where-Object { $_ -ne $PID -and $_ -notin $ids })
        if (-not $left -and -not $new) { return }
        foreach ($entry in $left) {
            try {
                $process = [Diagnostics.Process]::GetProcessById($entry.ProcessId)
                if ([MajikTestSlotJob]::Contains($process)) { $process.Kill() }
            } catch { }   # it ended by itself
        }
        if (-not $said -and $watch.Elapsed.TotalSeconds -gt 15) {
            [Console]::Error.WriteLine("test-slot: keeping the slot until these end: $($left.ProcessId -join ', ')")
            $said = $true
        }
        Start-Sleep -Milliseconds 100
    }
}

function Open-Slot([string] $Path) {
    try { return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'Read') }
    catch {
        $cause = $_.Exception.GetBaseException()
        # 32 sharing violation, 33 lock violation: someone holds the slot.
        if ($cause -is [IO.IOException] -and ($cause.HResult -band 0xFFFF) -in 32, 33) { return $null }
        throw
    }
}

function Read-Record([IO.Stream] $Stream) {
    try { return (New-Object IO.StreamReader($Stream)).ReadToEnd() | ConvertFrom-Json }
    catch { return $null }
}

function Read-HeldRecord([string] $Path) {
    try { $stream = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite') } catch { return $null }
    try { return Read-Record $stream } finally { $stream.Dispose() }
}

# The command of a wrapper that died without releasing its slot, if it still runs.
function Get-OrphanedCommand($Record) {
    $acquired = New-Object DateTime([long]$Record.since, [DateTimeKind]::Utc)
    $id = [int]$Record.pid
    $found = @(Get-CimInstance Win32_Process -Filter "ProcessId=$id OR ParentProcessId=$id" |
        Where-Object CreationDate)
    # A later process may have reused the wrapper's id; its children are not ours.
    $until = [DateTime]::MaxValue
    foreach ($process in $found) {
        if ($process.ProcessId -eq $id -and $process.CreationDate.ToUniversalTime() -gt $acquired) {
            $until = $process.CreationDate.ToUniversalTime()
        }
    }
    # The second of slack covers the coarser clock of process creation times.
    $found | Where-Object {
        $_.ParentProcessId -eq $id -and
        $_.Name -ne 'conhost.exe' -and
        $_.CreationDate.ToUniversalTime() -ge $acquired.AddSeconds(-1) -and
        # The command starts right after the slot is taken. A much later child
        # belongs to a reused id (after a crash and reboot, say) and could hold
        # the slot for as long as the machine is up.
        $_.CreationDate.ToUniversalTime() -lt $acquired.AddSeconds(60) -and
        $_.CreationDate.ToUniversalTime() -lt $until
    } | Select-Object -First 1
}

function Format-Holder([int] $Number, $Record) {
    if (-not $Record) { return "slot ${Number}: holder unknown" }
    $since = (New-Object DateTime([long]$Record.since, [DateTimeKind]::Utc)).ToLocalTime()
    $command = [string]$Record.command
    if ($command.Length -gt 100) { $command = $command.Substring(0, 100) + '...' }
    "slot ${Number}: pid $($Record.pid) since $($since.ToString('HH:mm:ss')) in $($Record.cwd) ($command)"
}

function Wait-Slot([string] $Directory, [int] $Count) {
    $said = $false
    while ($true) {
        $holders = @()
        foreach ($number in 1..$Count) {
            $path = Join-Path $Directory "slot-$number.lock"
            $stream = Open-Slot $path
            if (-not $stream) {
                $holders += Format-Holder $number (Read-HeldRecord $path)
                continue
            }
            # A record in a slot nobody holds: its wrapper was killed.
            $record = Read-Record $stream
            $orphan = if ($record) { Get-OrphanedCommand $record }
            if (-not $orphan) { return $stream }
            $stream.Dispose()
            $holders += (Format-Holder $number $record) + " [wrapper gone, pid $($orphan.ProcessId) still running]"
        }
        if (-not $said) {
            [Console]::Error.WriteLine("test-slot: waiting for a slot ($Count of $Count busy): $($holders -join '; ')")
            $said = $true
        }
        Start-Sleep -Seconds 1
    }
}

$ownsProcess = $false   # true when this process exists to run this script
$typed = @(Get-TypedArgument $args)
if (-not $ownsProcess) {
    # Called from a PowerShell session: run in a process of our own, which can go
    # into a job object without taking the session with it.
    & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @typed
    exit $LASTEXITCODE
}
$slots = $null
$next = 0
while ($next -lt $typed.Count -and $typed[$next] -match '^-Slots(?::(.*))?$') {
    if ($Matches[1]) { $slots = $Matches[1] } else { $next++; $slots = $typed[$next] }
    $next++
}
if ($next -lt $typed.Count -and $typed[$next] -eq '--') { $next++ }
if ($next -ge $typed.Count) { Stop-Usage 'usage: test-slot.ps1 [-Slots N] -- <command> [arguments]' 2 }
$name = $typed[$next]
$rest = @($typed | Select-Object -Skip ($next + 1))

if (-not $slots) { $slots = $env:MAJIK_TEST_SLOTS }
if (-not $slots) { $slots = '3' }
if ($slots -notmatch '^[1-9][0-9]{0,2}$') { Stop-Usage "the slot count must be a number from 1 to 999, not '$slots'" 2 }

# Before waiting: a command that cannot start should fail at once.
$command = Get-Command $name -CommandType Application, ExternalScript -ErrorAction SilentlyContinue |
    Select-Object -First 1
if (-not $command) { Stop-Usage "command not found: $name" 127 }

$slot = $null
$inJob = $false
$code = 1
$finished = $false
try {
    if (-not $env:MAJIK_TEST_SLOT_HELD) {
        # Before waiting: a caller that dies while we wait wants no run.
        Enter-RunJob
        $inJob = $true
        Watch-Caller

        $directory = $env:MAJIK_TEST_SLOT_DIR
        if (-not $directory) {
            $directory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'majik\test-slots'
        }
        $directory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($directory)
        [void][IO.Directory]::CreateDirectory($directory)

        $slot = Wait-Slot $directory ([int]$slots)
        $record = @{
            pid     = $PID
            since   = [DateTime]::UtcNow.Ticks
            cwd     = (Get-Location).ProviderPath
            command = (@($name) + $rest) -join ' '
        } | ConvertTo-Json -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($record)
        $slot.SetLength(0)
        $slot.Position = 0
        $slot.Write($bytes, 0, $bytes.Length)
        $slot.Flush()
        $env:MAJIK_TEST_SLOT_HELD = "$PID"
        # A reusable MSBuild node would die with a killed run, perhaps while
        # another build is using it.
        $env:MSBUILDDISABLENODEREUSE = '1'
    }

    # The command's stderr and exit code are its own business, not script errors.
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    $global:LASTEXITCODE = 0
    try {
        if ($command.CommandType -eq 'ExternalScript') {
            # A child shell, so the script's -Name options bind as parameters.
            & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File $command.Source @rest
        } else {
            & $command.Source @rest
        }
        $code = $global:LASTEXITCODE
    } catch {
        [Console]::Error.WriteLine("test-slot: could not run ${name}: $($_.Exception.Message)")
        $code = 126
    }
    $finished = $true
} catch {
    $finished = $true
    throw
} finally {
    if ($inJob) {
        # If this fails, the job still empties when this process ends.
        Stop-RunLeftover
        [MajikTestSlotJob]::Leave()
    }
    if ($slot) {
        # An empty slot file means "released"; see Get-OrphanedCommand.
        $slot.SetLength(0)
        $slot.Dispose()
    }
    # Ctrl+C skips "exit $code" below, and the process would then report success.
    if (-not $finished) { $host.SetShouldExit(130) }
}
exit $code
