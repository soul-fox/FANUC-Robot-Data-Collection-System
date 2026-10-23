-- 工艺参数表 / 分段工艺库：列用途 Write=下发写入，Display=仅界面展示（不参与筛选与下发）
-- 执行前请备份。可重复执行（已存在列会跳过）。

SET @db := DATABASE();

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'process_sheet_columns' AND COLUMN_NAME = 'column_kind'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE process_sheet_columns ADD COLUMN column_kind VARCHAR(16) NOT NULL DEFAULT ''Write'' AFTER sort_order',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'segment_process_columns' AND COLUMN_NAME = 'column_kind'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE segment_process_columns ADD COLUMN column_kind VARCHAR(16) NOT NULL DEFAULT ''Write'' AFTER sort_order',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
