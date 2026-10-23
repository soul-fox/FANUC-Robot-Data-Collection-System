-- 按设备的工艺参数表（表格模型；与旧 process_recipes 并行，主路径用本表）
-- 可重复执行：CREATE IF NOT EXISTS

CREATE TABLE IF NOT EXISTS process_sheets (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_name VARCHAR(100) NOT NULL COMMENT '所属设备名（device_configs.device_name）',
  name VARCHAR(100) NOT NULL COMMENT '表名称',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  priority INT NOT NULL DEFAULT 100 COMMENT '多表命中时数值越大越优先',
  description VARCHAR(500) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  INDEX idx_ps_device (device_name),
  INDEX idx_ps_device_enable (device_name, enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='设备工艺参数表';

CREATE TABLE IF NOT EXISTS process_sheet_columns (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  sheet_id BIGINT NOT NULL,
  param_name VARCHAR(100) NOT NULL COMMENT '参数名称（列头显示）',
  signal_config_id BIGINT NULL COMMENT '绑定信号配置 ID（可空=自定义地址）',
  address_type VARCHAR(30) NOT NULL DEFAULT '',
  address INT NULL,
  db_number INT NULL,
  start_byte INT NULL,
  bit INT NULL,
  data_type VARCHAR(30) NULL,
  address_raw VARCHAR(128) NULL,
  sort_order INT NOT NULL DEFAULT 0,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_psc_sheet (sheet_id),
  CONSTRAINT fk_psc_sheet FOREIGN KEY (sheet_id) REFERENCES process_sheets(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺参数表列（参数名+写入地址）';

CREATE TABLE IF NOT EXISTS process_sheet_rows (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  sheet_id BIGINT NOT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  sort_order INT NOT NULL DEFAULT 0,
  remark VARCHAR(200) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_psr_sheet (sheet_id),
  CONSTRAINT fk_psr_sheet FOREIGN KEY (sheet_id) REFERENCES process_sheets(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺参数表行';

CREATE TABLE IF NOT EXISTS process_sheet_row_conditions (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  row_id BIGINT NOT NULL,
  attribute_key VARCHAR(100) NOT NULL COMMENT '产品属性 Key',
  attribute_value VARCHAR(200) NOT NULL COMMENT '全等匹配值',
  display_order INT NOT NULL DEFAULT 0,
  INDEX idx_psrc_row (row_id),
  CONSTRAINT fk_psrc_row FOREIGN KEY (row_id) REFERENCES process_sheet_rows(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='行匹配条件（全部 AND 全等）';

CREATE TABLE IF NOT EXISTS process_sheet_cells (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  row_id BIGINT NOT NULL,
  column_id BIGINT NOT NULL,
  value_text VARCHAR(200) NOT NULL DEFAULT '',
  UNIQUE KEY uk_cell (row_id, column_id),
  INDEX idx_pscell_col (column_id),
  CONSTRAINT fk_pscell_row FOREIGN KEY (row_id) REFERENCES process_sheet_rows(id) ON DELETE CASCADE,
  CONSTRAINT fk_pscell_col FOREIGN KEY (column_id) REFERENCES process_sheet_columns(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='单元格数值';
