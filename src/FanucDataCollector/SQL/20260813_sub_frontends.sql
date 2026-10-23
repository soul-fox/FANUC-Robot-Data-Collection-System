-- 客户定制子前端（线边操作台布局）：多页 + 控件 JSON
-- 可重复执行：CREATE IF NOT EXISTS

CREATE TABLE IF NOT EXISTS sub_frontends (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  code VARCHAR(64) NOT NULL COMMENT 'URL 编码，如 weld-line-1',
  name VARCHAR(100) NOT NULL COMMENT '显示名称',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  nav_mode VARCHAR(20) NOT NULL DEFAULT 'sidebar' COMMENT 'sidebar | bottom',
  description VARCHAR(500) NULL,
  layout_json LONGTEXT NOT NULL COMMENT 'pages/widgets JSON',
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  UNIQUE KEY uk_sf_code (code),
  INDEX idx_sf_enable (enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='子前端布局配置';
