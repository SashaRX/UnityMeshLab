<#
.SYNOPSIS
Install, update or shrink a pool of native Windows self-hosted runners for the
Unity Tests workflow on this machine. Safe to run again at any time.
.DESCRIPTION
Each runner is a separate actions/runner instance under <Root>\runners\<n>,
registered to the repository with ONLY the labels in -Labels (no default
"self-hosted" label), so it receives only the jobs that ask for those labels
(Unity Tests) and never the jobs meant for the WSL host (Sonar coverage,
autofix with its logged-in CLIs).

What the script makes sure of, every run:
- PowerShell 7 (the EditMode runner script needs it): a portable copy in
  <Root>\tools when none is on PATH, checked against the release digest.
- A consumer template project for run-editmode-tests.ps1 at <Root>\template.
- The actions/runner zip (latest release, digest checked).
- -Count registered runner instances named <COMPUTERNAME>-meshlab-<n>; extra ones
  above -Count are unregistered and deleted.
- Per instance, a .env with MESHLAB_UNITY_PATH / MESHLAB_TEMPLATE_PROJECT /
  MESHLAB_POWERSHELL / MESHLAB_WORK_ROOT (test.yml prefers these over the repository variables,
  which hold the WSL host's paths) and a .path with Git Bash and PowerShell 7 first.
- Per instance, a Task Scheduler task that starts the runner hidden at logon of
  the current user and restarts it if it exits. Runners run as this user, not as a
  service account, because the Unity licence (entitlement) lives in this user's
  profile. Nothing here needs administrator rights.

Registration and removal tokens are fetched with the GitHub CLI at run time and
never written to disk. Requires `gh auth login` with admin rights on the repository.
.EXAMPLE
powershell -ExecutionPolicy Bypass -File Tools~/setup-windows-runners.ps1 -Count 3
.EXAMPLE
powershell -ExecutionPolicy Bypass -File Tools~/setup-windows-runners.ps1 -Count 0   # remove every runner of this machine
#>
param(
    [ValidateRange(0, 16)][int]$Count = 3,
    [string]$Root = 'C:\meshlab-ci',
    [string]$Repo = 'SashaRX/UnityMeshLab',
    [string[]]$Labels = @('meshlab-unity', 'windows'),
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe',
    [string]$PowerShellVersion = '7.7.1',
    # A job waits (at most 45 minutes) until this much memory is available; one test run peaks near 3 GB.
    [int]$MinAvailableMB = 6000,
    # After a job's memory check the next job on this machine waits this long, until the started
    # Unity has grown: the test shards of one run start this far apart on one machine.
    [ValidateRange(0, 600)][int]$SettleSeconds = 45,
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Write-Step([string]$text) { Write-Host "==> $text" }

function Invoke-Gh {
    $out = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "gh $($args -join ' ') failed with exit code $LASTEXITCODE" }
    return $out
}

# Download a release asset and check it against the sha256 digest GitHub publishes for it.
function Get-ReleaseAsset([string]$releaseRepo, [string]$tag, [string]$name, [string]$destination) {
    # Filtered here, not with --jq: Windows PowerShell mangles double quotes in native arguments.
    $release = (Invoke-Gh api "repos/$releaseRepo/releases/tags/$tag") -join "`n" | ConvertFrom-Json
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (!$asset) { throw "$releaseRepo $tag has no asset $name" }
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $destination -UseBasicParsing
    $hash = 'sha256:' + (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($asset.digest -and $hash -ne $asset.digest) {
        Remove-Item -LiteralPath $destination -Force
        throw "$name digest mismatch: got $hash, release says $($asset.digest)"
    }
}

# ---- checks ----
if (!(Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI (gh) is not installed' }
& gh auth status *> $null
if ($LASTEXITCODE -ne 0) { throw 'gh is not logged in: run gh auth login' }
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity editor missing: $UnityPath (install 6000.2.6f2 with Unity Hub)" }
$licensed = (Test-Path 'C:\ProgramData\Unity\Unity_lic.ulf') -or (Test-Path (Join-Path $env:LOCALAPPDATA 'Unity\licenses\UnityEntitlementLicense.xml'))
if (!$licensed) { Write-Warning 'No Unity licence found for this user: sign in to Unity Hub and activate a licence, or every test run will fail' }
$gitBin = Join-Path $env:ProgramFiles 'Git\bin'
if (!(Test-Path -LiteralPath (Join-Path $gitBin 'bash.exe'))) { throw "Git Bash missing at $gitBin (install Git for Windows)" }
New-Item -ItemType Directory -Force -Path $Root, (Join-Path $Root 'runners'), (Join-Path $Root 'downloads') | Out-Null

# ---- PowerShell 7 ----
$pwsh = (Get-Command pwsh.exe -ErrorAction SilentlyContinue).Source
if (!$pwsh) {
    # Under Root, not %LOCALAPPDATA%: a packaged app (such as an agent running this script) may see a private copy of AppData.
    $pwshDir = Join-Path $Root "tools\pwsh-$PowerShellVersion"
    $pwsh = Join-Path $pwshDir 'pwsh.exe'
    if (!(Test-Path -LiteralPath $pwsh)) {
        Write-Step "Installing portable PowerShell $PowerShellVersion to $pwshDir"
        $zip = Join-Path $Root "downloads\PowerShell-$PowerShellVersion-win-x64.zip"
        Get-ReleaseAsset 'PowerShell/PowerShell' "v$PowerShellVersion" "PowerShell-$PowerShellVersion-win-x64.zip" $zip
        Expand-Archive -LiteralPath $zip -DestinationPath $pwshDir -Force
    }
}
Write-Step "PowerShell 7: $pwsh"

# ---- consumer template project ----
# run-editmode-tests.ps1 copies Assets, Packages and ProjectSettings from here into a fresh
# project per run and adds the package; Unity fills in the rest of ProjectSettings.
# The same packages as the WSL host's template: no AI module (NavMesh) and no Burst, so both hosts
# compile and run the same set of tests.
$template = Join-Path $Root 'template'
$manifest = @'
{
  "dependencies": {
    "com.autodesk.fbx": "5.1.1",
    "com.unity.formats.fbx": "5.1.5",
    "com.unity.settings-manager": "2.1.0",
    "com.unity.test-framework": "1.6.0",
    "com.unity.timeline": "1.8.9",
    "com.unity.modules.animation": "1.0.0",
    "com.unity.modules.assetbundle": "1.0.0",
    "com.unity.modules.audio": "1.0.0",
    "com.unity.modules.imageconversion": "1.0.0",
    "com.unity.modules.imgui": "1.0.0",
    "com.unity.modules.jsonserialize": "1.0.0",
    "com.unity.modules.physics": "1.0.0",
    "com.unity.modules.ui": "1.0.0",
    "com.unity.modules.unitywebrequest": "1.0.0"
  },
  "testables": []
}
'@
$unityVersion = Split-Path -Leaf (Split-Path -Parent (Split-Path -Parent $UnityPath))
New-Item -ItemType Directory -Force -Path (Join-Path $template 'Assets'), (Join-Path $template 'Packages'), (Join-Path $template 'ProjectSettings') | Out-Null
Set-Content -LiteralPath (Join-Path $template 'Packages\manifest.json') -Value $manifest -Encoding ASCII
Set-Content -LiteralPath (Join-Path $template 'ProjectSettings\ProjectVersion.txt') -Value "m_EditorVersion: $unityVersion" -Encoding ASCII
Write-Step "Template project: $template (Unity $unityVersion)"

# ---- actions/runner ----
$runnerTag = Invoke-Gh api repos/actions/runner/releases/latest --jq .tag_name
$runnerVersion = $runnerTag.TrimStart('v')
$runnerZip = Join-Path $Root "downloads\actions-runner-win-x64-$runnerVersion.zip"
if (!(Test-Path -LiteralPath $runnerZip)) {
    Write-Step "Downloading actions/runner $runnerVersion"
    Get-ReleaseAsset 'actions/runner' $runnerTag "actions-runner-win-x64-$runnerVersion.zip" $runnerZip
}

$computer = $env:COMPUTERNAME
$user = "$env:USERDOMAIN\$env:USERNAME"
$taskFolder = '\GitHubRunners\'
$labelList = $Labels -join ','

# ---- job-started hook: wait for free memory ----
# On a workstation the owner's own editors can take most of the RAM; a test run that starts then
# gets allocation failures (xatlas returns no atlas) and fails tests that pass elsewhere. Each job
# waits until the machine has MESHLAB_MIN_AVAILABLE_MB available, at most 45 minutes (then it starts
# anyway with a warning, so a busy owner does not hold the queue forever).
$hook = Join-Path $Root 'hooks\wait-for-memory.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $hook) | Out-Null
@'
$need = [int]$env:MESHLAB_MIN_AVAILABLE_MB
if ($need -le 0) { exit 0 }
# One runner at a time checks and starts: runners that pick up jobs together must not all see the
# same free memory. The lock is held a while after the check, until the started Unity has grown.
$lockPath = Join-Path $PSScriptRoot 'wait-for-memory.lock'
$deadline = (Get-Date).AddMinutes(45)
$lock = $null
while (!$lock) {
    try { $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { Start-Sleep -Seconds 5 }
}
try {
    while ($true) {
        $available = [int](Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory).AvailableMBytes
        if ($available -ge $need) { Write-Output "Available memory $available MB (needs $need MB): starting."; break }
        if ((Get-Date) -ge $deadline) { Write-Output "::warning::Only $available MB available after 45 minutes (needs $need MB); starting anyway rather than holding the queue."; break }
        Write-Output "Available memory $available MB, waiting for $need MB..."
        Start-Sleep -Seconds 30
    }
    $settle = 120
    if ($env:MESHLAB_SETTLE_SECONDS) { $settle = [int]$env:MESHLAB_SETTLE_SECONDS }
    Start-Sleep -Seconds $settle
} finally { $lock.Dispose() }
'@ | Set-Content -LiteralPath $hook -Encoding ASCII
$runnersRoot = Join-Path $Root 'runners'
$registered = @(Invoke-Gh api "repos/$Repo/actions/runners" --paginate --jq '.runners[] | .name')

function Get-TaskName([int]$n) { "$computer-meshlab-$n" }

function Remove-Instance([string]$dir, [string]$name) {
    $task = Get-ScheduledTask -TaskPath $taskFolder -TaskName $name -ErrorAction SilentlyContinue
    if ($task) {
        Stop-ScheduledTask -TaskPath $taskFolder -TaskName $name -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskPath $taskFolder -TaskName $name -Confirm:$false
    }
    # A stopped task can leave its Runner.Listener behind; stop only the processes of this folder.
    Get-CimInstance Win32_Process -Filter "Name='Runner.Listener.exe' OR Name='Runner.Worker.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir + '\', [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath (Join-Path $dir '.runner')) {
        $removeToken = Invoke-Gh api -X POST "repos/$Repo/actions/runners/remove-token" --jq .token
        Push-Location $dir
        try { & .\config.cmd remove --token $removeToken | Out-Host } finally { Pop-Location }
    }
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}

# ---- shrink: instances above -Count ----
foreach ($dir in Get-ChildItem -LiteralPath $runnersRoot -Directory) {
    $n = 0
    if (![int]::TryParse($dir.Name, [ref]$n) -or $n -le $Count) { continue }
    Write-Step "Removing runner $(Get-TaskName $n)"
    Remove-Instance $dir.FullName (Get-TaskName $n)
}

# ---- grow / repair: instances 1..Count ----
for ($n = 1; $n -le $Count; $n++) {
    $name = Get-TaskName $n
    $dir = Join-Path $runnersRoot $n
    $configured = Test-Path -LiteralPath (Join-Path $dir '.runner')
    if ($configured -and ($registered -notcontains $name)) {
        Write-Step "$name was removed on GitHub; registering it again"
        Remove-Instance $dir $name
        $configured = $false
    }
    if (!$configured) {
        Write-Step "Registering $name with labels $labelList"
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Expand-Archive -LiteralPath $runnerZip -DestinationPath $dir -Force
        $token = Invoke-Gh api -X POST "repos/$Repo/actions/runners/registration-token" --jq .token
        Push-Location $dir
        try {
            & .\config.cmd --unattended --url "https://github.com/$Repo" --token $token --name $name `
                --labels $labelList --no-default-labels --work _work --replace | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "config.cmd failed for $name (exit $LASTEXITCODE)" }
        } finally { Pop-Location }
    } else {
        Write-Step "$name is registered"
    }

    # Job environment, loaded by the runner at start: this host's paths, read by test.yml
    # before the repository variables, and a PATH with Git Bash (shell: bash) and PowerShell 7 first.
    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $envText = @(
        "MESHLAB_UNITY_PATH=$UnityPath"
        "MESHLAB_TEMPLATE_PROJECT=$template"
        "MESHLAB_POWERSHELL=$pwsh"
        # Generated test projects: a short path, since some transfer captures pass 260 characters under %TEMP%.
        "MESHLAB_WORK_ROOT=$(Join-Path $Root 'w')"
        # Every job first waits for free memory (see the hook above).
        "ACTIONS_RUNNER_HOOK_JOB_STARTED=$hook"
        "MESHLAB_MIN_AVAILABLE_MB=$MinAvailableMB"
        "MESHLAB_SETTLE_SECONDS=$SettleSeconds"
        ('PATH=' + (@($gitBin, (Split-Path -Parent $pwsh), $machinePath, $userPath) -join ';'))
    ) -join "`n"
    $envFile = Join-Path $dir '.env'
    $envChanged = !(Test-Path -LiteralPath $envFile) -or ((Get-Content -LiteralPath $envFile -Raw).TrimEnd() -ne $envText)
    # LF only: the runner keeps a CR as part of the value (a path ending in CR is not found).
    if ($envChanged) { [IO.File]::WriteAllText($envFile, $envText + "`n", [Text.Encoding]::ASCII) }

    # Start at logon, hidden, restarted if it exits; one instance at a time.
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\conhost.exe" `
        -Argument "--headless `"$dir\run.cmd`"" -WorkingDirectory $dir
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
        -MultipleInstances IgnoreNew -StartWhenAvailable
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskPath $taskFolder -TaskName $name -Action $action -Trigger $trigger `
        -Settings $settings -Principal $principal -Description "GitHub Actions runner $name for $Repo" -Force | Out-Null
    $running = (Get-ScheduledTask -TaskPath $taskFolder -TaskName $name).State -eq 'Running'
    $busy = @(Get-CimInstance Win32_Process -Filter "Name='Runner.Worker.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir + '\', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    $pending = Join-Path $dir '.env.pending-restart'
    if ($running -and $busy -and ($envChanged -or (Test-Path -LiteralPath $pending))) {
        # Never cancel a job: write .env now, restart on a later run of this script when idle.
        Write-Warning "$name is running a job; its new environment applies after a restart. Run this script again when it is idle."
        Set-Content -LiteralPath $pending -Value '' -Encoding ASCII
    } elseif ($running -and ($envChanged -or (Test-Path -LiteralPath $pending))) {
        Remove-Item -LiteralPath $pending -ErrorAction SilentlyContinue
        # The runner reads .env only at start.
        Write-Step "${name}: environment changed, restarting it"
        Stop-ScheduledTask -TaskPath $taskFolder -TaskName $name
        Get-CimInstance Win32_Process -Filter "Name='Runner.Listener.exe' OR Name='Runner.Worker.exe'" |
            Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir + '\', [StringComparison]::OrdinalIgnoreCase) } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        $running = $false
    }
    if (!$NoStart -and !$running) { Start-ScheduledTask -TaskPath $taskFolder -TaskName $name }
}

Start-Sleep -Seconds 10
Write-Step 'Runners of this machine on GitHub:'
((Invoke-Gh api "repos/$Repo/actions/runners?per_page=100") -join "`n" | ConvertFrom-Json).runners |
    Where-Object { $_.name -like "$computer-meshlab-*" } |
    ForEach-Object { '{0}  {1}  busy={2}  [{3}]' -f $_.name, $_.status, $_.busy, (($_.labels | ForEach-Object name) -join ',') } |
    Out-Host
