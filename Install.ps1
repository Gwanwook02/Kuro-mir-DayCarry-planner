[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(ParameterSetName = 'Build')]
    [switch]$BuildOnly,

    [Parameter(ParameterSetName = 'Remove')]
    [switch]$DisableStartup
)

$ErrorActionPreference = 'Stop'
$startupFolder = [Environment]::GetFolderPath([Environment+SpecialFolder]::Startup)
if ([string]::IsNullOrWhiteSpace($startupFolder) -and -not $BuildOnly) {
    throw '현재 사용자의 Windows 시작프로그램 폴더를 찾을 수 없습니다.'
}

if ($DisableStartup) {
    $shortcutPath = Join-Path $startupFolder 'MySchedule.lnk'
    if (Test-Path -LiteralPath $shortcutPath) {
        Remove-Item -LiteralPath $shortcutPath
    }
    Write-Host 'Windows 로그인 자동 시작을 해제했습니다.'
    return
}

$projectPath = Join-Path $PSScriptRoot 'Planner\Planner.csproj'
$publishFolder = Join-Path $PSScriptRoot 'Planner\bin\Release\net10.0-windows\publish-folder-backup'
$dotnet = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
& $dotnet publish $projectPath -c Release -r win-x64 --self-contained true -o $publishFolder --nologo -clp:Summary
if ($LASTEXITCODE -ne 0) {
    throw "일정관리 앱 빌드가 실패했습니다. 종료 코드 $LASTEXITCODE"
}
$applicationPath = Join-Path $publishFolder 'MySchedule.exe'

if (-not $BuildOnly) {
    $shortcutPath = Join-Path $startupFolder 'MySchedule.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $applicationPath
    $shortcut.WorkingDirectory = $publishFolder
    $shortcut.Description = '나만의 일정관리'
    $shortcut.Save()
    Write-Host '다음 Windows 로그인부터 일정관리 앱이 자동 실행됩니다.'
}
Write-Host $applicationPath
