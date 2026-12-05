<#
.SYNOPSIS
  停服务 → 覆盖程序文件 →（可选）跑库迁移 → 启服务。
  默认不覆盖 appsettings.Production.json / license 文件。

.PARAMETER PublishDir
  新版本发布目录（内含 FanucDataCollector.exe）

.PARAMETER InstallDir
  现场安装目录

.PARAMETER ServiceName
  服务名

.PARAMETER RunDbMigrate
  升级后执行 deploy/db-migrate.ps1

.PARAMETER ConnectionString
  传给 db-migrate；空则让迁移脚本自己读配置
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)]
  [string]$PublishDir,
  [Parameter(Mandatory = $true)]
  [string]$InstallDir,
  [string]$ServiceName = "FanucDataCollector",
  [switch]$RunDbMigrate,
  [string]$ConnectionString = ""
)

$ErrorActionPreference = "Stop"
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw "请以管理员身份运行"
}

$PublishDir = (Resolve-Path $PublishDir).Path
if (-not (Test-Path (Join-Path $PublishDir "FanucDataCollector.exe"))) {
  throw "发布目录缺少 FanucDataCollector.exe: $PublishDir"
}
if (-not (Test-Path $InstallDir)) {
  New-Item -ItemType Directory -Path $InstallDir | Out-Null
}

$preserveNames = @(
  'appsettings.Production.json',
  'appsettings.Local.json',
  'license.json',
  'license.lic'
)

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') {
  Write-Host "停止服务 $ServiceName ..."
  Stop-Service -Name $ServiceName -Force
  Start-Sleep -Seconds 2
}

Write-Host "备份需保留的外置文件..."
$backupRoot = Join-Path $env:TEMP ("FanucUpgradeBackup_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
New-Item -ItemType Directory -Path $backupRoot | Out-Null
foreach ($name in $preserveNames) {
  $p = Join-Path $InstallDir $name
  if (Test-Path $p) {
    Copy-Item $p (Join-Path $backupRoot $name) -Force
  }
}

Write-Host "同步程序文件 $PublishDir -> $InstallDir （跳过外置配置）..."
Get-ChildItem $PublishDir -Recurse -File | ForEach-Object {
  $rel = $_.FullName.Substring($PublishDir.Length).TrimStart('\')
  $leaf = Split-Path $rel -Leaf
  if ($preserveNames -contains $leaf) {
    # 发布物里若带了模板，不覆盖现场
    $destCheck = Join-Path $InstallDir $rel
    if (Test-Path $destCheck) { return }
  }
  $dest = Join-Path $InstallDir $rel
  $destParent = Split-Path $dest -Parent
  if (-not (Test-Path $destParent)) {
    New-Item -ItemType Directory -Path $destParent | Out-Null
  }
  Copy-Item $_.FullName $dest -Force
}

# 恢复外置配置（防止发布目录误带同名文件覆盖后又被上面跳过逻辑漏掉）
foreach ($name in $preserveNames) {
  $bak = Join-Path $backupRoot $name
  if (Test-Path $bak) {
    Copy-Item $bak (Join-Path $InstallDir $name) -Force
  }
}

if ($RunDbMigrate) {
  $migrate = Join-Path $PSScriptRoot "db-migrate.ps1"
  if (-not (Test-Path $migrate)) { throw "找不到 $migrate" }
  Write-Host "执行数据库迁移..."
  if ($ConnectionString) {
    & $migrate -ConnectionString $ConnectionString
  } else {
    $prodCfg = Join-Path $InstallDir "appsettings.Production.json"
    if (Test-Path $prodCfg) {
      & $migrate -AppSettingsPath $prodCfg
    } else {
      & $migrate
    }
  }
}

# 升级时补齐 failure 恢复（不改 depend=，避免覆盖现场已配依赖）
if ($svc) {
  & sc.exe failure $ServiceName reset= 3600 actions= restart/5000/restart/30000/restart/60000 | Out-Host
  & sc.exe failureflag $ServiceName 1 | Out-Host
  Write-Host "启动服务 $ServiceName ..."
  Start-Service -Name $ServiceName
}

Write-Host "升级完成。外置配置备份于: $backupRoot"
