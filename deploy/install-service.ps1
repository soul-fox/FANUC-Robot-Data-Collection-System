<#
.SYNOPSIS
  将 FanucDataCollector 注册为 Windows 服务（需管理员）。

.PARAMETER ExePath
  已发布的 FanucDataCollector.exe 完整路径

.PARAMETER ServiceName
  服务名，默认 FanucDataCollector

.PARAMETER DisplayName
  显示名

.PARAMETER DependOn
  可选服务依赖（例如 MySQL80）。空则不配置 depend=，避免现场 MySQL 服务名不同导致装不上。

.NOTES
  程序需已包含 UseWindowsService()，否则 SCM 可能报 1053。
  不修改、不覆盖外置配置。请事先准备好 exe 同目录下的 appsettings.Production.json。
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)]
  [string]$ExePath,
  [string]$ServiceName = "FanucDataCollector",
  [string]$DisplayName = "FANUC Robot Data Collection",
  [string]$Description = "工业数据采集与工艺下发服务",
  [string]$DependOn = ""
)

$ErrorActionPreference = "Stop"
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw "请以管理员身份运行"
}

$ExePath = (Resolve-Path $ExePath).Path
if (-not (Test-Path $ExePath)) { throw "找不到程序: $ExePath" }

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
  throw "服务已存在: $ServiceName。升级请用 upgrade-service.ps1，卸载请用 uninstall-service.ps1"
}

# sc create 不会把工作目录设为 exe 目录；工作目录由 UseWindowsService() 在进程内设为 BaseDirectory
$binPath = "`"$ExePath`""
& sc.exe create $ServiceName binPath= $binPath start= auto DisplayName= $DisplayName | Out-Host
if ($LASTEXITCODE -ne 0) { throw "sc create 失败，exit=$LASTEXITCODE" }

& sc.exe description $ServiceName $Description | Out-Host

# 异常退出后自动重启：5s / 30s / 60s；3600s 后重置失败计数
& sc.exe failure $ServiceName reset= 3600 actions= restart/5000/restart/30000/restart/60000 | Out-Host
& sc.exe failureflag $ServiceName 1 | Out-Host

if (-not [string]::IsNullOrWhiteSpace($DependOn)) {
  & sc.exe config $ServiceName depend= $DependOn | Out-Host
  Write-Host "已设置依赖: $DependOn"
}
else {
  Write-Host "未设置 depend=（如需等 MySQL，可重跑: sc.exe config $ServiceName depend= MySQL80）"
}

Write-Host "已创建服务 $ServiceName"
Write-Host "请确认外置配置存在（勿用安装包覆盖现场连接串）："
Write-Host "  $(Split-Path $ExePath)\appsettings.Production.json"
Write-Host "启动: Start-Service $ServiceName"
