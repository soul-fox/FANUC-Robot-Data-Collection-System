-- 工艺参数列：值来源随信号切换（value_switch_signal_id + value_switch_map）
-- 执行前请备份。可重复执行。

SET @db := DATABASE();

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'value_switch_signal_id'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN value_switch_signal_id BIGINT NULL AFTER lookup_column_key',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'value_switch_map'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN value_switch_map VARCHAR(2000) NULL AFTER value_switch_signal_id',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
