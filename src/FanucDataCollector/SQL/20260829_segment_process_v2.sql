-- 分段工艺库 v2：对齐工艺参数表（列/行/条件/单元格）+ 写入组（组内连续、组间可断）
-- 若已执行旧版 20260829_segment_process.sql，请执行本脚本升级

CREATE TABLE IF NOT EXISTS segment_process_libraries (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_name VARCHAR(100) NOT NULL,
  name VARCHAR(100) NOT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  priority INT NOT NULL DEFAULT 100,
  description VARCHAR(500) NULL,
  max_segments INT NOT NULL DEFAULT 10,
  segment_count_mode VARCHAR(30) NOT NULL DEFAULT 'Fixed',
  segment_count_signal_config_id BIGINT NULL,
  gap_signals_json JSON NULL,
  session_ttl_seconds INT NOT NULL DEFAULT 600,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  INDEX idx_spl_device (device_name),
  INDEX idx_spl_device_enable (device_name, enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺库（库2，表格模型）';

-- 升级：去掉旧 JSON 写入字段（若存在）
SET @db := DATABASE();
SET @sql := (
  SELECT IF(
    EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=@db AND TABLE_NAME='segment_process_libraries' AND COLUMN_NAME='write_mode'),
    'ALTER TABLE segment_process_libraries DROP COLUMN write_mode, DROP COLUMN write_config_json',
    'SELECT 1'
  )
);
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

-- 旧范围表若存在则删除（改用行/列模型；无生产数据时直接重建）
DROP TABLE IF EXISTS segment_process_range_params;
DROP TABLE IF EXISTS segment_process_ranges;

CREATE TABLE IF NOT EXISTS segment_process_columns (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  library_id BIGINT NOT NULL,
  param_name VARCHAR(100) NOT NULL COMMENT '如焊接速度/电流/送丝速度/摆幅',
  address_type VARCHAR(30) NOT NULL DEFAULT 'R',
  address_offset INT NOT NULL DEFAULT 0 COMMENT '相对本组起点的偏移（组内连续）',
  db_number INT NULL,
  start_byte_offset INT NULL,
  bit INT NULL,
  data_type VARCHAR(30) NULL,
  sort_order INT NOT NULL DEFAULT 0,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_spc_lib (library_id),
  CONSTRAINT fk_spc_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺参数列';

CREATE TABLE IF NOT EXISTS segment_process_write_groups (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  library_id BIGINT NOT NULL,
  segment_index INT NOT NULL COMMENT '第几组/段，从1开始',
  address_type VARCHAR(30) NOT NULL DEFAULT 'R',
  base_address INT NOT NULL DEFAULT 0 COMMENT '本组写入起点（组间可不连续）',
  db_number INT NULL,
  start_byte INT NULL,
  bit INT NULL,
  data_type VARCHAR(30) NULL,
  address_raw VARCHAR(128) NULL,
  signal_config_id BIGINT NULL,
  INDEX idx_spwg_lib (library_id),
  UNIQUE KEY uk_spwg_lib_seg (library_id, segment_index),
  CONSTRAINT fk_spwg_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段写入组起点（组内用列偏移展开）';

CREATE TABLE IF NOT EXISTS segment_process_rows (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  library_id BIGINT NOT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  sort_order INT NOT NULL DEFAULT 0,
  priority INT NOT NULL DEFAULT 100,
  remark VARCHAR(200) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_sprow_lib (library_id),
  CONSTRAINT fk_sprow_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺数据行';

CREATE TABLE IF NOT EXISTS segment_process_row_conditions (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  row_id BIGINT NOT NULL,
  source_type VARCHAR(30) NOT NULL DEFAULT 'SegmentGap' COMMENT 'SegmentGap|ProductAttribute|Signal|Custom',
  source_key VARCHAR(100) NOT NULL DEFAULT '' COMMENT '属性Key/自定义名；Signal时可空',
  signal_config_id BIGINT NULL,
  operator VARCHAR(20) NOT NULL DEFAULT 'Between' COMMENT 'Equals|Between|Gt|Gte|Lt|Lte',
  value_text VARCHAR(200) NULL COMMENT 'Equals 等用',
  min_value DOUBLE NULL COMMENT 'Between/比较用',
  max_value DOUBLE NULL,
  display_order INT NOT NULL DEFAULT 0,
  INDEX idx_sprc_row (row_id),
  CONSTRAINT fk_sprc_row FOREIGN KEY (row_id) REFERENCES segment_process_rows(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='行匹配条件（键值对，键可来自缝隙/属性/信号/自定义）';

CREATE TABLE IF NOT EXISTS segment_process_cells (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  row_id BIGINT NOT NULL,
  column_id BIGINT NOT NULL,
  value_text VARCHAR(200) NOT NULL DEFAULT '',
  UNIQUE KEY uk_spcell (row_id, column_id),
  INDEX idx_spcell_col (column_id),
  CONSTRAINT fk_spcell_row FOREIGN KEY (row_id) REFERENCES segment_process_rows(id) ON DELETE CASCADE,
  CONSTRAINT fk_spcell_col FOREIGN KEY (column_id) REFERENCES segment_process_columns(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='单元格数值';

CREATE TABLE IF NOT EXISTS segment_process_sessions (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_name VARCHAR(100) NOT NULL,
  library_id BIGINT NOT NULL,
  status VARCHAR(30) NOT NULL DEFAULT 'Ready',
  gaps_json JSON NOT NULL,
  matches_json JSON NULL,
  composed_json JSON NULL,
  error_message VARCHAR(500) NULL,
  work_order_id BIGINT NULL,
  product_id BIGINT NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  expires_at DATETIME(6) NOT NULL,
  INDEX idx_sps_device_status (device_name, status),
  INDEX idx_sps_expires (expires_at),
  CONSTRAINT fk_sps_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺待下发会话';
