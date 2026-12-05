-- 工单类型：启用/禁用开关
-- 执行前请备份。可重复执行（已存在列会跳过）。

SET @db := DATABASE();

SET @exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'work_order_types' AND COLUMN_NAME = 'enable'
);
SET @sql := IF(@exists = 0,
  'ALTER TABLE work_order_types ADD COLUMN enable TINYINT(1) NOT NULL DEFAULT 1 AFTER production_line_id',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
