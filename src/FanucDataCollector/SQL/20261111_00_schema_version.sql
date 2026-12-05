-- 数据库脚本版本登记表（供 deploy/db-migrate.ps1 按序、幂等执行）
-- 可重复执行

CREATE TABLE IF NOT EXISTS schema_version (
  script_name VARCHAR(255) NOT NULL COMMENT 'SQL 文件名，如 20261111_00_schema_version.sql',
  applied_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  checksum VARCHAR(64) NULL COMMENT '脚本内容 SHA256（可选）',
  success TINYINT(1) NOT NULL DEFAULT 1,
  message VARCHAR(500) NULL,
  PRIMARY KEY (script_name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='库结构脚本执行记录';
