<#
.SYNOPSIS
  停止并删除 Windows 服务（不删除程序目录与外置配置）。
#>
[CmdletBinding()]
param(
  [string]$ServiceName = "FanucDataCollector"
)

$ErrorActionPreference = "Stop"
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw "请以管理员身份运行"
}

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $svc) {
  Write-Host "服务不存在: $ServiceName"
  exit 0
}

if ($svc.Status -ne 'Stopped') {
  Stop-Service -Name $ServiceName -Force
  Start-Sleep -Seconds 2
}
& sc.exe delete $ServiceName | Out-Host
Write-Host "已删除服务 $ServiceName（程序文件与配置未动）"
