-- 工艺参数表：条件列/参数列支持中间表来源
-- 执行前请备份。可重复执行。

SET @db := DATABASE();

-- 条件列：中间表 Id
SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_condition_columns' AND COLUMN_NAME = 'lookup_table_id'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_condition_columns ADD COLUMN lookup_table_id BIGINT NULL AFTER signal_config_id',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

-- 参数列：值来源 Sheet|Lookup
SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'value_source'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN value_source VARCHAR(16) NOT NULL DEFAULT ''Sheet'' AFTER column_kind',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'lookup_table_id'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN lookup_table_id BIGINT NULL AFTER value_source',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'lookup_column_key'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN lookup_column_key VARCHAR(100) NULL AFTER lookup_table_id',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
