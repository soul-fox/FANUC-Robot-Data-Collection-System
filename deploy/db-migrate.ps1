<#
.SYNOPSIS
  按序、幂等执行 FanucDataCollector/SQL 下的增量脚本（登记 schema_version）。

.DESCRIPTION
  - 默认只处理文件名匹配 20*.sql 的增量脚本（不含 DB.sql 全量基线）
  - 已在 schema_version 中的脚本跳过
  - Duplicate column / already exists 类错误视为成功（兼容历史手跑脚本）
  - 现有库首次接入：先 -BaselineExisting，再正常跑，避免重放旧脚本

.PARAMETER ConnectionString
  MySQL 连接串；不传则尝试读 appsettings / appsettings.Production.json

.PARAMETER SqlDir
  SQL 目录；默认相对本脚本定位到 src/FanucDataCollector/SQL

.PARAMETER BaselineExisting
  仅登记当前所有 20*.sql 为已成功，不执行（用于老库接入）

.PARAMETER FromScript
  可选：只执行该文件名及之后的脚本（按文件名排序）

.EXAMPLE
  .\db-migrate.ps1 -BaselineExisting
  .\db-migrate.ps1
  .\db-migrate.ps1 -ConnectionString "server=127.0.0.1;port=3306;database=device_collection;user=root;password=1234;SslMode=None;"
#>
[CmdletBinding()]
param(
  [string]$ConnectionString = "",
  [string]$SqlDir = "",
  [string]$AppSettingsPath = "",
  [switch]$BaselineExisting,
  [string]$FromScript = ""
)

$ErrorActionPreference = "Stop"

function Get-RepoPaths {
  $deployDir = $PSScriptRoot
  $repoRoot = Split-Path $deployDir -Parent
  $defaultSql = Join-Path $repoRoot "src\FanucDataCollector\SQL"
  $defaultApp = Join-Path $repoRoot "src\FanucDataCollector\appsettings.json"
  $defaultProd = Join-Path $repoRoot "src\FanucDataCollector\appsettings.Production.json"
  return [pscustomobject]@{
    DeployDir = $deployDir
    RepoRoot  = $repoRoot
    SqlDir    = $defaultSql
    AppSettings = $defaultApp
    AppSettingsProduction = $defaultProd
  }
}

function Read-ConnectionStringFromJson([string]$path) {
  if (-not (Test-Path $path)) { return "" }
  try {
    $json = Get-Content -Raw -Encoding UTF8 $path | ConvertFrom-Json
    return [string]$json.ConnectionStrings.DefaultConnection
  } catch {
    Write-Warning "无法解析配置: $path — $($_.Exception.Message)"
    return ""
  }
}

function Parse-MysqlConn([string]$cs) {
  $map = @{}
  foreach ($part in ($cs -split ';')) {
    if ([string]::IsNullOrWhiteSpace($part)) { continue }
    $kv = $part -split '=', 2
    if ($kv.Count -ne 2) { continue }
    $map[$kv[0].Trim().ToLowerInvariant()] = $kv[1].Trim()
  }
  $server = $map['server']
  if (-not $server) { $server = $map['host'] }
  $port = $map['port']; if (-not $port) { $port = '3306' }
  $db = $map['database']; if (-not $db) { $db = $map['initial catalog'] }
  $user = $map['user']; if (-not $user) { $user = $map['uid'] }; if (-not $user) { $user = $map['username'] }
  $pwd = $map['password']; if (-not $pwd) { $pwd = $map['pwd'] }
  if (-not $server -or -not $db -or -not $user) {
    throw "连接串缺少 server/database/user。当前: $cs"
  }
  return [pscustomobject]@{ Server = $server; Port = $port; Database = $db; User = $user; Password = $pwd }
}

function Assert-MysqlCli {
  $mysql = Get-Command mysql -ErrorAction SilentlyContinue
  if (-not $mysql) {
    throw "未找到 mysql 命令行客户端。请安装 MySQL Client，或将 mysql.exe 加入 PATH 后重试。"
  }
  return $mysql.Source
}

function Invoke-Mysql([string]$mysqlExe, $conn, [string]$sql, [switch]$Batch) {
  $tmp = [System.IO.Path]::GetTempFileName() + ".sql"
  try {
    # mysql 客户端在 Windows 下对 UTF8 BOM 敏感，写无 BOM
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($tmp, $sql, $utf8NoBom)
    $argList = @(
      "-h", $conn.Server,
      "-P", $conn.Port,
      "-u", $conn.User,
      "--database", $conn.Database,
      "--default-character-set=utf8mb4",
      "--batch", "--raw", "--silent"
    )
    if ($conn.Password) {
      $argList += "-p$($conn.Password)"
    }
    $argList += @("-e", "source $(($tmp -replace '\\','/'))")
    $output = & $mysqlExe @argList 2>&1
    $code = $LASTEXITCODE
    return [pscustomobject]@{ ExitCode = $code; Output = ($output | Out-String) }
  } finally {
    Remove-Item -Force $tmp -ErrorAction SilentlyContinue
  }
}

function Test-IgnorableMysqlError([string]$text) {
  if ([string]::IsNullOrWhiteSpace($text)) { return $false }
  $patterns = @(
    'Duplicate column',
    'Duplicate key name',
    'already exists',
    'Can''t DROP',
    'check that column/key exists'
  )
  foreach ($p in $patterns) {
    if ($text -match [regex]::Escape($p)) { return $true }
    if ($text -like "*$p*") { return $true }
  }
  return $false
}

function Ensure-SchemaVersion([string]$mysqlExe, $conn) {
  $ddl = @"
CREATE TABLE IF NOT EXISTS schema_version (
  script_name VARCHAR(255) NOT NULL,
  applied_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  checksum VARCHAR(64) NULL,
  success TINYINT(1) NOT NULL DEFAULT 1,
  message VARCHAR(500) NULL,
  PRIMARY KEY (script_name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
"@
  $r = Invoke-Mysql $mysqlExe $conn $ddl
  if ($r.ExitCode -ne 0 -and -not (Test-IgnorableMysqlError $r.Output)) {
    throw "创建 schema_version 失败: $($r.Output)"
  }
}

function Get-AppliedScripts([string]$mysqlExe, $conn) {
  $r = Invoke-Mysql $mysqlExe $conn "SELECT script_name FROM schema_version WHERE success=1;"
  if ($r.ExitCode -ne 0) { throw "读取 schema_version 失败: $($r.Output)" }
  $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
  foreach ($line in ($r.Output -split "`r?`n")) {
    $name = $line.Trim()
    if ($name) { [void]$set.Add($name) }
  }
  return $set
}

function Register-Script([string]$mysqlExe, $conn, [string]$name, [string]$checksum, [bool]$ok, [string]$message) {
  $msg = ($message -replace "'", "''")
  if ($msg.Length -gt 480) { $msg = $msg.Substring(0, 480) }
  $success = if ($ok) { 1 } else { 0 }
  $sql = @"
INSERT INTO schema_version (script_name, checksum, success, message)
VALUES ('$name', '$checksum', $success, '$msg')
ON DUPLICATE KEY UPDATE
  applied_at = CURRENT_TIMESTAMP,
  checksum = VALUES(checksum),
  success = VALUES(success),
  message = VALUES(message);
"@
  $r = Invoke-Mysql $mysqlExe $conn $sql
  if ($r.ExitCode -ne 0) {
    throw "登记 schema_version 失败 ($name): $($r.Output)"
  }
}

function Get-ScriptChecksum([string]$path) {
  return (Get-FileHash -Algorithm SHA256 -Path $path).Hash
}

# ---- main ----
$paths = Get-RepoPaths
if (-not $SqlDir) { $SqlDir = $paths.SqlDir }
if (-not (Test-Path $SqlDir)) { throw "SQL 目录不存在: $SqlDir" }

if (-not $ConnectionString) {
  if ($AppSettingsPath) {
    $ConnectionString = Read-ConnectionStringFromJson $AppSettingsPath
  } else {
    $ConnectionString = Read-ConnectionStringFromJson $paths.AppSettingsProduction
    if (-not $ConnectionString) {
      $ConnectionString = Read-ConnectionStringFromJson $paths.AppSettings
    }
  }
}
if (-not $ConnectionString) {
  throw "未提供 ConnectionString，且未能从 appsettings 读取 DefaultConnection"
}

$conn = Parse-MysqlConn $ConnectionString
$mysqlExe = Assert-MysqlCli

Write-Host "MySQL $($conn.Server):$($conn.Port) / $($conn.Database)"
Write-Host "SQL 目录: $SqlDir"

Ensure-SchemaVersion $mysqlExe $conn

$scripts = Get-ChildItem -Path $SqlDir -File -Filter "20*.sql" |
  Sort-Object Name

if ($FromScript) {
  $scripts = $scripts | Where-Object { $_.Name -ge $FromScript }
}

$applied = Get-AppliedScripts $mysqlExe $conn
Write-Host "已登记成功脚本: $($applied.Count) 个；待扫描: $($scripts.Count) 个"

if ($BaselineExisting) {
  $n = 0
  foreach ($f in $scripts) {
    if ($applied.Contains($f.Name)) { continue }
    $sum = Get-ScriptChecksum $f.FullName
    Register-Script $mysqlExe $conn $f.Name $sum $true "baseline: marked without execute"
    $n++
    Write-Host "[BASELINE] $($f.Name)"
  }
  Write-Host "完成：新登记 $n 个（未执行 SQL）。之后直接再跑本脚本即可只执行新增文件。"
  exit 0
}

$ran = 0
$skipped = 0
$failed = 0
foreach ($f in $scripts) {
  if ($applied.Contains($f.Name)) {
    $skipped++
    continue
  }
  $sum = Get-ScriptChecksum $f.FullName
  $sqlText = Get-Content -Raw -Encoding UTF8 $f.FullName
  Write-Host "[RUN] $($f.Name) ..."
  $r = Invoke-Mysql $mysqlExe $conn $sqlText
  if ($r.ExitCode -eq 0 -or (Test-IgnorableMysqlError $r.Output)) {
    $msg = if ($r.ExitCode -ne 0) { "ignored: $($r.Output.Trim())" } else { "ok" }
    Register-Script $mysqlExe $conn $f.Name $sum $true $msg
    $ran++
    Write-Host "[OK] $($f.Name)"
  } else {
    Register-Script $mysqlExe $conn $f.Name $sum $false $r.Output
    $failed++
    Write-Host "[FAIL] $($f.Name)"
    Write-Host $r.Output
    throw "迁移在 $($f.Name) 失败，已停止后续脚本。修复后重跑即可（失败记录可被覆盖更新）。"
  }
}

Write-Host "完成：执行 $ran，跳过 $skipped，失败 $failed"
