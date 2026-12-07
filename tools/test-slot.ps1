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
leak a slot. If only the wrapper was killed and the command it started is still
running, the slot stays busy until that command ends.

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
$outerHeld = $env:MAJIK_TEST_SLOT_HELD
$code = 1
$finished = $false
try {
    # Our own id there means another runspace of this process, not an outer run.
    if (-not $outerHeld -or $outerHeld -eq "$PID") {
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
    if ($slot) {
        # An empty slot file means "released"; see Get-OrphanedCommand.
        $slot.SetLength(0)
        $slot.Dispose()
        $env:MAJIK_TEST_SLOT_HELD = $outerHeld
    }
    # Ctrl+C skips "exit $code" below, and the process would then report success.
    if (-not $finished -and $ownsProcess) { $host.SetShouldExit(130) }
}
exit $code
