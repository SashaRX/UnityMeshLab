#requires -Version 7.0
<#
.SYNOPSIS
Deterministic memory-hook regression tests; no real memory queries or runner edits.
.EXAMPLE
pwsh -NoProfile -File Tools~/wait-for-memory.test.ps1
#>
param([string]$Hook = (Join-Path $PSScriptRoot 'wait-for-memory.ps1'))
$ErrorActionPreference = 'Stop'
. $Hook -DefineFunctionsOnly
$originalOpen = ${function:Open-MemoryHookLock}
$originalAvailable = ${function:Get-MemoryHookAvailableMB}
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('meshlab-memory-hook-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $sandbox | Out-Null
$script:cases = 0
$script:failures = [Collections.Generic.List[string]]::new()

function Check([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw $Description }
}

function Expect-Throw([scriptblock]$Body, [string]$Message) {
    $caught = $null
    try { & $Body | Out-Null } catch { $caught = $_.Exception.Message }
    Check ($null -ne $caught) "Expected failure containing '$Message'."
    Check ($caught.Contains($Message)) "Expected '$Message', got '$caught'."
}

function Reset-Fixture {
    $script:now = 1000.0
    $script:reads = 0
    $script:lockAttempts = 0
    $script:blockedUntil = 0.0
    $script:memory = { 8000L }
    $script:afterSleep = { }
    $script:lockFile = Join-Path $sandbox ('lock-' + [Guid]::NewGuid().ToString('N'))
}

function Get-MemoryHookClock { $script:now }
function Start-MemoryHookSleep([double]$Seconds) {
    Check ($Seconds -gt 0) "Nonpositive sleep $Seconds."
    $script:now += $Seconds
    & $script:afterSleep
}
function Get-MemoryHookAvailableMB {
    $script:reads++
    & $script:memory
}
function Open-MemoryHookLock([string]$Path) {
    $script:lockAttempts++
    if ($script:now -lt $script:blockedUntil) { return $null }
    & $originalOpen $Path
}
function Set-Previous([string]$Text) {
    [IO.File]::WriteAllText($script:lockFile, $Text, [Text.Encoding]::ASCII)
}
function Invoke-Hook([int]$Settle = 45, [int]$Timeout = 2700, [int]$Minimum = 6000) {
    Invoke-MemoryAdmission -MinimumMB $Minimum -SettleSeconds $Settle -TimeoutSeconds $Timeout -LockPath $script:lockFile
}
function Check-Unlocked {
    $handle = [IO.File]::Open($script:lockFile, 'OpenOrCreate', 'ReadWrite', 'None')
    $handle.Dispose()
}
function Test-Case([string]$Name, [scriptblock]$Body) {
    $script:cases++
    Reset-Fixture
    try {
        & $Body
        Write-Output "PASS $Name"
    } catch {
        $script:failures.Add($Name)
        Write-Output "FAIL ${Name}: $($_.Exception.Message)"
    }
}

try {
    Test-Case 'defaults retain 6000 MB and legacy 120-second fallback' {
        $settings = Get-MemoryHookSettings -Minimum '' -Settle ''
        Check ($settings.Minimum -eq 6000 -and $settings.Settle -eq 120) 'Unsafe defaults.'
    }
    Test-Case 'configured stricter minimum and 45-second settle are retained' {
        $settings = Get-MemoryHookSettings -Minimum '9000' -Settle '45'
        Check ($settings.Minimum -eq 9000 -and $settings.Settle -eq 45) 'Settings not retained.'
    }
    Test-Case 'invalid or disabled memory settings fail closed' {
        foreach ($value in @('0', '-1', '5999', 'garbage', 'NaN', '2147483648', ' ')) {
            Expect-Throw { Get-MemoryHookSettings -Minimum $value -Settle '45' } 'MESHLAB_MIN_AVAILABLE_MB'
        }
    }
    Test-Case 'invalid or shortened settle settings fail closed' {
        foreach ($value in @('0', '-1', '44', '601', 'garbage', 'NaN', '45.5', ' ')) {
            Expect-Throw { Get-MemoryHookSettings -Minimum '6000' -Settle $value } 'MESHLAB_SETTLE_SECONDS'
        }
    }
    Test-Case 'a new lock waits the full cooldown and rechecks memory' {
        $r = Invoke-Hook
        Check ($r.TotalSeconds -eq 45 -and $r.CooldownSeconds -eq 45) 'New lock did not wait 45 s.'
        Check ($script:reads -eq 3 -and $r.AvailableMB -eq 8000) 'Memory was not re-read after cooldown sleeps.'
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '1045') 'Admission timestamp not stored.'
        Check-Unlocked
    }
    Test-Case 'four admissions remain at least the configured 45 seconds apart' {
        $times = @()
        for ($i = 0; $i -lt 4; $i++) { $null = Invoke-Hook; $times += $script:now }
        Check (($times -join ',') -eq '1045,1090,1135,1180') "Admission times: $times."
    }
    Test-Case 'legacy 120-second spacing is preserved' {
        Set-Previous '995'
        $r = Invoke-Hook -Settle 120
        Check ($r.TotalSeconds -eq 115) 'Legacy spacing was shortened.'
    }
    Test-Case 'an old admission does not add an unnecessary new cooldown' {
        Set-Previous '900'
        $r = Invoke-Hook
        Check ($r.TotalSeconds -eq 0 -and $script:reads -eq 1) 'Old admission caused another sleep.'
    }
    Test-Case 'memory waiting also satisfies cooldown without lowering threshold' {
        Set-Previous '1000'
        $script:memory = { if ($script:now -lt 1060) { 5999L } else { 6000L } }
        $r = Invoke-Hook
        Check ($r.TotalSeconds -eq 60 -and $r.MemorySeconds -eq 60 -and $r.CooldownSeconds -eq 0) 'Memory wait was followed by redundant cooldown.'
        Check ($r.AvailableMB -eq 6000) 'Admission occurred below threshold.'
    }
    Test-Case 'memory falling during cooldown is detected before admission' {
        $script:memory = { if ($script:now -ge 1030 -and $script:now -lt 1090) { 4000L } else { 8000L } }
        $r = Invoke-Hook
        Check ($r.TotalSeconds -eq 90 -and $r.MemorySeconds -eq 60) 'Stale initial memory sample admitted job.'
        Check ($r.AvailableMB -eq 8000) 'Final memory sample was not fresh.'
    }
    Test-Case 'configured memory above 6000 is enforced' {
        Set-Previous '900'
        $script:memory = { if ($script:now -lt 1030) { 8999L } else { 9000L } }
        $r = Invoke-Hook -Minimum 9000
        Check ($r.TotalSeconds -eq 30 -and $r.AvailableMB -eq 9000) 'Configured threshold was lowered.'
    }
    Test-Case 'lock contention uses the same total timeout and fails closed' {
        $script:blockedUntil = 9999
        Expect-Throw { Invoke-Hook -Timeout 12 } 'waiting for the admission lock; job not admitted'
        Check ($script:now -eq 1012 -and $script:reads -eq 0) 'Lock wait exceeded deadline or queried memory without lock.'
    }
    Test-Case 'time spent waiting for the lock counts toward total deadline' {
        $script:blockedUntil = 1010
        Expect-Throw { Invoke-Hook -Timeout 25 } 'job not admitted'
        Check ($script:now -eq 1025) 'Deadline was reset after lock acquisition.'
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '') 'Failed job wrote admission state.'
        Check-Unlocked
    }
    Test-Case 'permanent memory shortage times out without starting anyway' {
        Set-Previous '900'
        $script:memory = { 5000L }
        Expect-Throw { Invoke-Hook -Timeout 65 } 'job not admitted'
        Check ($script:now -eq 1065) 'Memory timeout was not bounded.'
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '900') 'Failed admission changed state.'
        Check-Unlocked
    }
    Test-Case 'memory query failure releases lock without admitting' {
        $script:memory = { throw 'counter unavailable' }
        Expect-Throw { Invoke-Hook } 'counter unavailable'
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '') 'Query failure wrote admission state.'
        Check-Unlocked
    }
    Test-Case 'state write failure releases lock and fails the admission' {
        Set-Previous '900'
        $savedWriter = ${function:Write-MemoryHookAdmission}
        try {
            function Write-MemoryHookAdmission { throw 'state write failed' }
            Expect-Throw { Invoke-Hook } 'state write failed'
        } finally { ${function:Write-MemoryHookAdmission} = $savedWriter }
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '900') 'Failed state write admitted the job.'
        Check-Unlocked
    }
    Test-Case 'lock access errors fail without silently bypassing admission' {
        $savedOpener = ${function:Open-MemoryHookLock}
        try {
            function Open-MemoryHookLock { throw [UnauthorizedAccessException]::new('lock access denied') }
            Expect-Throw { Invoke-Hook } 'lock access denied'
        } finally { ${function:Open-MemoryHookLock} = $savedOpener }
        Check ($script:now -eq 1000 -and $script:reads -eq 0) 'Lock access failure bypassed gate.'
    }
    Test-Case 'memory query crossing deadline cannot admit' {
        Set-Previous '900'
        $script:memory = { $script:now += 16; 8000L }
        Expect-Throw { Invoke-Hook -Timeout 15 } 'reading memory; job not admitted'
        Check ([IO.File]::ReadAllText($script:lockFile) -eq '900') 'Expired query admitted.'
        Check-Unlocked
    }
    Test-Case 'invalid future and oversized timestamp state takes full cooldown' {
        foreach ($value in @('bad', 'NaN', 'Infinity', '-1', '1001', ('9' * 129))) {
            Reset-Fixture
            Set-Previous $value
            $r = Invoke-Hook
            Check ($r.TotalSeconds -eq 45) "Invalid state '$value' shortened cooldown."
        }
    }
    Test-Case 'fractional timestamps never shorten cooldown and are culture independent' {
        $oldCulture = [Globalization.CultureInfo]::CurrentCulture
        try {
            [Globalization.CultureInfo]::CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo('de-DE')
            Set-Previous '999.5'
            $r = Invoke-Hook
            Check ($r.TotalSeconds -eq 44.5) 'Timestamp read used current culture.'
            Check ([IO.File]::ReadAllText($script:lockFile) -eq '1044.5') 'Timestamp write used current culture.'
        } finally { [Globalization.CultureInfo]::CurrentCulture = $oldCulture }
    }
    Test-Case 'real exclusive lock rejects a second opener and can be reacquired' {
        $first = & $originalOpen $script:lockFile
        try {
            $second = & $originalOpen $script:lockFile
            if ($second) { $second.Dispose() }
            Check ($null -eq $second) 'A second caller acquired the same lock.'
        } finally { $first.Dispose() }
        Check-Unlocked
    }
    Test-Case 'memory counter parsing rejects missing negative and malformed values' {
        function Get-CimInstance { $script:counter }
        foreach ($value in @($null, '-1', 'bad')) {
            $script:counter = [pscustomobject]@{ AvailableMBytes = $value }
            Expect-Throw { & $originalAvailable } 'valid AvailableMBytes'
        }
        $script:counter = [pscustomobject]@{ AvailableMBytes = 6000L }
        Check ((& $originalAvailable) -eq 6000) 'Valid memory counter was rejected.'
    }
    Test-Case 'installed entry point returns failure for an unsafe environment' {
        $oldMinimum = $env:MESHLAB_MIN_AVAILABLE_MB
        try {
            $env:MESHLAB_MIN_AVAILABLE_MB = '0'
            $pwsh = (Get-Process -Id $PID).Path
            $message = (& $pwsh -NoProfile -File $Hook 2>&1) -join "`n"
            Check ($LASTEXITCODE -eq 1) 'Hook entry point falsely succeeded.'
            Check ($message.Contains('::error::') -and $message.Contains('MESHLAB_MIN_AVAILABLE_MB')) 'Hook error was not surfaced.'
        } finally { $env:MESHLAB_MIN_AVAILABLE_MB = $oldMinimum }
    }
    Test-Case 'GitHub dot-sourced hook entry point enforces admission and returns failure' {
        $oldMinimum = $env:MESHLAB_MIN_AVAILABLE_MB
        try {
            $env:MESHLAB_MIN_AVAILABLE_MB = '0'
            $pwsh = (Get-Process -Id $PID).Path
            $quotedHook = $Hook.Replace("'", "''")
            $message = (& $pwsh -NoProfile -Command ". '$quotedHook'" 2>&1) -join "`n"
            Check ($LASTEXITCODE -eq 1) 'GitHub dot-sourcing skipped admission.'
            Check ($message.Contains('::error::') -and $message.Contains('MESHLAB_MIN_AVAILABLE_MB')) 'Dot-sourced hook failure was not surfaced.'
        } finally { $env:MESHLAB_MIN_AVAILABLE_MB = $oldMinimum }
    }
    Write-Output "$($script:cases - $script:failures.Count)/$script:cases memory-hook regression tests passed."
    if ($script:failures.Count) { throw "Failed: $($script:failures -join ', ')" }
} finally {
    Remove-Item -LiteralPath $sandbox -Recurse -Force
}
# GitHub's pwsh wrapper forwards LASTEXITCODE. The negative controls above
# deliberately returned 1; only the completed test harness decides this status.
exit 0
