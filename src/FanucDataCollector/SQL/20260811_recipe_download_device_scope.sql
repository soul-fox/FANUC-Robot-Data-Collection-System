-- R5：下发任务记录设备范围，便于重试保持 Scoped Download
-- 可重复执行：列已存在时跳过

SET @col_exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE()
    AND TABLE_NAME = 'recipe_download_tasks'
    AND COLUMN_NAME = 'device_scope'
);
SET @sql := IF(@col_exists = 0,
  'ALTER TABLE recipe_download_tasks ADD COLUMN device_scope VARCHAR(100) NULL COMMENT ''下发设备范围；空=当时全量'' AFTER product_type_id',
  'SELECT 1');
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
