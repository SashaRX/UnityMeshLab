#requires -Version 5.1
<#
.SYNOPSIS
Admit a runner job only with enough available memory and spacing between admissions.
.DESCRIPTION
Installed by setup-windows-runners.ps1; changing this repository copy does not
change an installed runner. The exclusive lock is shared by every runner under
one Root. Its contents record the previous admission using the system monotonic
clock. Waiting for memory also satisfies the cooldown; a fresh memory reading
is required immediately before admission. Missing or invalid state waits the
full cooldown. A timeout or a failed memory query fails the job closed.

This is a pre-job hook: checkout, project preparation and Unity launch happen
after it returns. The cooldown spaces job admissions; it cannot establish that
the preceding job's Unity process has already grown. It is not a RAM reservation.
#>
param([switch]$DefineFunctionsOnly)
$ErrorActionPreference = 'Stop'

function Get-MemoryHookSettings {
    param([string]$Minimum = $env:MESHLAB_MIN_AVAILABLE_MB,
          [string]$Settle = $env:MESHLAB_SETTLE_SECONDS)
    $minimumValue = 6000
    if (![string]::IsNullOrEmpty($Minimum)) {
        if (![int]::TryParse($Minimum, [ref]$minimumValue) -or $minimumValue -lt 6000) {
            throw 'MESHLAB_MIN_AVAILABLE_MB must be an integer of at least 6000; memory protection cannot be disabled.'
        }
    }
    # Keep the old fallback for a runner whose .env has not been updated.
    $settleValue = 120
    if (![string]::IsNullOrEmpty($Settle)) {
        if (![int]::TryParse($Settle, [ref]$settleValue) -or $settleValue -lt 45 -or $settleValue -gt 600) {
            throw 'MESHLAB_SETTLE_SECONDS must be an integer from 45 through 600.'
        }
    }
    [pscustomobject]@{ Minimum = $minimumValue; Settle = $settleValue }
}

function Get-MemoryHookClock {
    # Stopwatch uses the system monotonic counter, shared across processes on
    # Windows. Wall-clock corrections cannot shorten the admission interval.
    [Diagnostics.Stopwatch]::GetTimestamp() / [double][Diagnostics.Stopwatch]::Frequency
}

function Start-MemoryHookSleep([double]$Seconds) {
    Start-Sleep -Milliseconds ([int][Math]::Ceiling($Seconds * 1000))
}

function Get-MemoryHookAvailableMB([int]$OperationTimeoutSeconds = 30) {
    $sample = @(Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory -ErrorAction Stop -OperationTimeoutSec $OperationTimeoutSeconds)
    $available = 0L
    if ($sample.Count -ne 1 -or $null -eq $sample[0].AvailableMBytes -or
        ![long]::TryParse([string]$sample[0].AvailableMBytes, [ref]$available) -or $available -lt 0) {
        throw 'Cannot read a valid AvailableMBytes counter; refusing to admit the job.'
    }
    $available
}

function Open-MemoryHookLock([string]$Path) {
    try { [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { $null }
}

function Read-MemoryHookAdmission([IO.FileStream]$Lock, [double]$Now) {
    $previous = 0.0
    $valid = $false
    if ($Lock.Length -gt 0 -and $Lock.Length -le 128) {
        $Lock.Position = 0
        $reader = [IO.StreamReader]::new($Lock, [Text.Encoding]::ASCII, $false, 128, $true)
        try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $valid = [double]::TryParse($text.Trim(), [Globalization.NumberStyles]::Float,
            [Globalization.CultureInfo]::InvariantCulture, [ref]$previous) -and
            ![double]::IsNaN($previous) -and ![double]::IsInfinity($previous) -and
            $previous -ge 0 -and $previous -le $Now
    }
    # Empty old lock files, damaged state and a counter from before a reboot
    # (greater than the current counter) all take the conservative path.
    [pscustomobject]@{ Valid = $valid; Seconds = $previous }
}

function Write-MemoryHookAdmission([IO.FileStream]$Lock, [double]$Now) {
    $bytes = [Text.Encoding]::ASCII.GetBytes($Now.ToString('R', [Globalization.CultureInfo]::InvariantCulture))
    $Lock.Position = 0
    $Lock.SetLength(0)
    $Lock.Write($bytes, 0, $bytes.Length)
    $Lock.Flush($true)
}

function Invoke-MemoryAdmission {
    param(
        [ValidateRange(6000, 2147483647)][int]$MinimumMB = 6000,
        [ValidateRange(45, 600)][int]$SettleSeconds = 120,
        [ValidateRange(1, 2700)][int]$TimeoutSeconds = 2700,
        [string]$LockPath = (Join-Path $PSScriptRoot 'wait-for-memory.lock')
    )
    $started = Get-MemoryHookClock
    $deadline = $started + $TimeoutSeconds
    $lock = $null
    $lockSeconds = 0.0
    $memorySeconds = 0.0
    $cooldownSeconds = 0.0
    $nextLockLog = $started
    Write-Host "Memory hook: minimum=$MinimumMB MB, settle=$SettleSeconds s, timeout=$TimeoutSeconds s."
    try {
        while (!$lock) {
            $now = Get-MemoryHookClock
            if ($now -ge $deadline) { throw "Memory hook timed out after $TimeoutSeconds s waiting for the admission lock; job not admitted." }
            $lock = Open-MemoryHookLock $LockPath
            if ($lock) { break }
            if ($now -ge $nextLockLog) {
                Write-Host ('Memory hook: waiting for admission lock ({0:N1} s elapsed).' -f ($now - $started))
                $nextLockLog = $now + 30
            }
            Start-MemoryHookSleep ([Math]::Min([double]5, $deadline - $now))
        }
        $now = Get-MemoryHookClock
        $lockSeconds = $now - $started
        Write-Host ('Memory hook: acquired admission lock after {0:N1} s.' -f $lockSeconds)
        $previous = Read-MemoryHookAdmission $lock $now
        $admitAfter = if ($previous.Valid) { $previous.Seconds + $SettleSeconds } else { $now + $SettleSeconds }
        if (!$previous.Valid) { Write-Host 'Memory hook: no valid previous admission; waiting the full cooldown.' }

        while ($true) {
            $now = Get-MemoryHookClock
            if ($now -ge $deadline) { throw "Memory hook timed out after $TimeoutSeconds s waiting for memory/cooldown; job not admitted." }
            $queryTimeout = [int][Math]::Max([double]1, [Math]::Min([double]30, [Math]::Floor($deadline - $now)))
            $available = Get-MemoryHookAvailableMB -OperationTimeoutSeconds $queryTimeout
            $now = Get-MemoryHookClock
            if ($now -ge $deadline) { throw "Memory hook timed out after $TimeoutSeconds s reading memory; job not admitted." }
            $remainingCooldown = [Math]::Max([double]0, $admitAfter - $now)
            if ($available -ge $MinimumMB -and $remainingCooldown -le 0) {
                # Persist while holding the same lock, then release it in finally.
                # A write failure is fatal: another job must not see stale state.
                Write-MemoryHookAdmission $lock $now
                $result = [pscustomobject]@{
                    AvailableMB = $available; MinimumMB = $MinimumMB; SettleSeconds = $SettleSeconds
                    LockSeconds = $lockSeconds; MemorySeconds = $memorySeconds
                    CooldownSeconds = $cooldownSeconds; TotalSeconds = $now - $started
                }
                Write-Host ('Memory hook admitted: available={0} MB, minimum={1} MB, settle={2} s; lock={3:N1} s, memory={4:N1} s, cooldown={5:N1} s, total={6:N1} s.' -f
                    $available, $MinimumMB, $SettleSeconds, $lockSeconds, $memorySeconds, $cooldownSeconds, $result.TotalSeconds)
                return $result
            }
            if ($available -lt $MinimumMB) {
                Write-Host "Memory hook: available=$available MB, waiting for $MinimumMB MB."
                $wait = [Math]::Min([double]30, $deadline - $now)
                Start-MemoryHookSleep $wait
                $memorySeconds += (Get-MemoryHookClock) - $now
            } else {
                # Re-read memory after sleeping; do not admit using a stale sample.
                $wait = [Math]::Min([double]30, [Math]::Min($remainingCooldown, $deadline - $now))
                Write-Host ('Memory hook: cooldown remaining={0:N1} s; available={1} MB.' -f $remainingCooldown, $available)
                Start-MemoryHookSleep $wait
                $cooldownSeconds += (Get-MemoryHookClock) - $now
            }
        }
    } finally {
        if ($lock) { $lock.Dispose() }
    }
}

# GitHub dot-sources PowerShell hooks. Both -File and dot-sourced invocations must
# enforce admission; only the explicit test harness switch suppresses execution.
if (!$DefineFunctionsOnly) {
    try {
        $settings = Get-MemoryHookSettings
        $null = Invoke-MemoryAdmission -MinimumMB $settings.Minimum -SettleSeconds $settings.Settle
    } catch {
        Write-Output "::error::$($_.Exception.Message)"
        exit 1
    }
}
