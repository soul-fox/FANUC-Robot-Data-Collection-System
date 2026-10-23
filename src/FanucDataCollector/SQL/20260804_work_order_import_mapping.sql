-- 工单导入映射适配器：客户 JSON 字段 → 标准收单契约
-- 首次安装执行；可重复执行需自行判断列/表是否已存在

CREATE TABLE IF NOT EXISTS work_order_import_profiles (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  name VARCHAR(100) NOT NULL,
  source_system VARCHAR(50) NOT NULL DEFAULT 'Import' COMMENT '写入工单的 source_system 默认值',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  description VARCHAR(500) NULL,
  -- JSON 数组：[{ "sourcePath":"WO_NO", "targetField":"orderNo", "defaultValue":null }]
  mappings_json LONGTEXT NOT NULL,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  INDEX idx_woip_enable (enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
