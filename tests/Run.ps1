param([switch]$Run, [string[]]$Scenario = @(), [switch]$PublishedSmoke)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$projectRoot = (Get-Item -LiteralPath $root).Parent.FullName
$planner = Join-Path $projectRoot 'Planner'
$id = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$runRoot = Join-Path (Join-Path $root 'artifacts') $id
$snapshot = Join-Path $runRoot 'Planner'
$checks = Join-Path $runRoot 'harness'
$scratch = Join-Path $runRoot 'temp'
foreach ($directory in @($snapshot, $checks, $scratch)) {
    [void][IO.Directory]::CreateDirectory($directory)
}

# Copy only project inputs, then check the whole file set and every hash again.
# Neither restore nor build ever opens the live project as an MSBuild project.
function Get-PlannerInputs {
    Get-ChildItem -LiteralPath $planner -File -Recurse | Where-Object {
        $_.FullName.Substring($planner.Length + 1) -notmatch '(^|[\\/])(bin|obj|\.git)([\\/]|$)' -and $_.Name -ne '.gitignore'
    } | Sort-Object FullName
}
$inputs = @(Get-PlannerInputs)
$hashes = [ordered]@{}
foreach ($file in $inputs) {
    $relative = $file.FullName.Substring($planner.Length + 1)
    $destination = Join-Path $snapshot $relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    [IO.File]::Copy($file.FullName, $destination)
    $hashes[$relative] = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
}
$verified = @(Get-PlannerInputs)
if ($verified.Count -ne $inputs.Count) { throw 'The source file set changed during the snapshot. Run again.' }
foreach ($file in $verified) {
    $relative = $file.FullName.Substring($planner.Length + 1)
    if ($hashes[$relative] -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {
        throw "The source changed during the snapshot: $relative. Run again."
    }
}
[IO.File]::WriteAllText((Join-Path $runRoot 'source-hashes.json'), ($hashes | ConvertTo-Json))
foreach ($file in Get-ChildItem -LiteralPath $root -File | Where-Object Extension -in '.cs', '.csproj') {
    [IO.File]::Copy($file.FullName, (Join-Path $checks $file.Name))
}
$config = Join-Path $runRoot 'NuGet.Config'
[IO.File]::WriteAllText($config, '<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>')
$vars = @{
    DOTNET_CLI_HOME = (Join-Path $runRoot 'dotnet-home'); NUGET_PACKAGES = (Join-Path $runRoot 'packages');
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'; DOTNET_CLI_TELEMETRY_OPTOUT = '1'; DOTNET_NOLOGO = '1';
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0';
    DOTNET_GENERATE_ASPNET_CERTIFICATE = '0'; MSBUILDDISABLENODEREUSE = '1'; TEMP = $scratch; TMP = $scratch
    DOTNET_CLI_USE_MSBUILD_SERVER = '0'
}
$dotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if (Test-Path -LiteralPath $dotnet) {
    $vars.DOTNET_ROOT = [IO.Path]::GetDirectoryName($dotnet)
    $vars.DOTNET_ROOT_X64 = $vars.DOTNET_ROOT
} else { $dotnet = 'dotnet' }
$previous = @{}
foreach ($key in $vars.Keys) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
    [Environment]::SetEnvironmentVariable($key, $vars[$key], 'Process')
}
if (-not ('PlannerQa.WorkerMode' -as [type])) {
    Add-Type -Namespace PlannerQa -Name WorkerMode -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint GetErrorMode();
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
'@
}
# Limit native error dialogs to the test process tree. Keep failures visible
# in the test report and exit code. Restore the shell's original mode below.
$originalMode = [PlannerQa.WorkerMode]::GetErrorMode()
[void][PlannerQa.WorkerMode]::SetErrorMode($originalMode -bor 0x0003)
Push-Location -LiteralPath $checks
try {
    & $dotnet restore PlannerAcceptance.csproj --configfile $config -p:NuGetAudit=false --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Offline restore failed.' }
    & $dotnet build PlannerAcceptance.csproj --no-restore --configuration Release -p:UseSharedCompilation=false --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    Write-Output "Source snapshot and build: $runRoot"
    if ($Run) {
        & (Join-Path $checks 'bin\Release\net10.0-windows\PlannerAcceptance.exe') --isolated-suite @Scenario
        if ($LASTEXITCODE -ne 0) { throw "Acceptance failures. See $runRoot\results.txt" }
    }
    if ($PublishedSmoke) {
        & (Join-Path $checks 'bin\Release\net10.0-windows\PlannerAcceptance.exe') --published-smoke
        if ($LASTEXITCODE -ne 0) { throw "Published smoke failed. See $runRoot\published.txt" }
    }
} finally {
    [void][PlannerQa.WorkerMode]::SetErrorMode($originalMode)
    Pop-Location
    foreach ($key in $vars.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
}
