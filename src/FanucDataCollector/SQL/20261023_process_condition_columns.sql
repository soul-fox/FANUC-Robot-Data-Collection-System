-- 工艺参数表：匹配条件列（表级可定制，导入时可 1:1 绑定）
-- 执行前请备份。可重复执行。

SET @db := DATABASE();

CREATE TABLE IF NOT EXISTS process_sheet_condition_columns (
  id BIGINT NOT NULL AUTO_INCREMENT,
  sheet_id BIGINT NOT NULL,
  name VARCHAR(100) NOT NULL,
  source_type VARCHAR(30) NOT NULL DEFAULT 'ProductAttribute',
  attribute_key VARCHAR(100) NOT NULL DEFAULT '',
  signal_config_id BIGINT NULL,
  source_switch_signal_id BIGINT NULL,
  source_key_map VARCHAR(2000) NULL,
  sort_order INT NOT NULL DEFAULT 0,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  PRIMARY KEY (id),
  KEY ix_ps_cond_cols_sheet (sheet_id),
  CONSTRAINT fk_ps_cond_cols_sheet
    FOREIGN KEY (sheet_id) REFERENCES process_sheets (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_row_conditions' AND COLUMN_NAME = 'condition_column_id'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_row_conditions ADD COLUMN condition_column_id BIGINT NULL AFTER row_id',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @idx := (
  SELECT COUNT(*) FROM information_schema.STATISTICS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_row_conditions' AND INDEX_NAME = 'ix_ps_row_cond_col'
);
SET @sql := IF(@idx = 0,
  'ALTER TABLE process_sheet_row_conditions ADD INDEX ix_ps_row_cond_col (condition_column_id)',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
