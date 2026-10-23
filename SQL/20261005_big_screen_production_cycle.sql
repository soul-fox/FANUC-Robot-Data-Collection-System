-- 大屏产量：单件开窗记录 + 日汇总增加产品类型
-- 可重复执行（忽略已存在列/索引失败时请手工确认）

CREATE TABLE IF NOT EXISTS big_screen_production_cycles (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  screen_id VARCHAR(64) NOT NULL,
  screen_code VARCHAR(64) NOT NULL DEFAULT '',
  widget_id VARCHAR(128) NOT NULL,
  station_code VARCHAR(64) NOT NULL DEFAULT '',
  status VARCHAR(16) NOT NULL,
  start_at DATETIME(6) NOT NULL,
  end_at DATETIME(6) NULL,
  duration_ms INT NOT NULL DEFAULT 0,
  close_reason VARCHAR(32) NOT NULL DEFAULT '',
  product_type VARCHAR(128) NOT NULL DEFAULT '',
  qty DECIMAL(18,3) NOT NULL DEFAULT 1,
  ok_qty DECIMAL(18,3) NULL,
  cycle_sec DECIMAL(12,3) NULL,
  last_json LONGTEXT NULL,
  avg_json LONGTEXT NULL,
  computed_json LONGTEXT NULL,
  sample_count INT NOT NULL DEFAULT 0,
  created_at DATETIME(6) NOT NULL,
  KEY ix_bs_prod_widget_time (screen_id, widget_id, start_at),
  KEY ix_bs_prod_type_time (widget_id, product_type, start_at),
  KEY ix_bs_prod_status (status)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='大屏产量开窗（一件一行）';

-- 日汇总增加产品类型（空字符串=未分类）
SET @col := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE()
    AND TABLE_NAME = 'production_stat_daily'
    AND COLUMN_NAME = 'product_type'
);
SET @sql := IF(@col = 0,
  'ALTER TABLE production_stat_daily ADD COLUMN product_type VARCHAR(128) NOT NULL DEFAULT '''' AFTER metric_kind',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @idx := (
  SELECT COUNT(*) FROM information_schema.STATISTICS
  WHERE TABLE_SCHEMA = DATABASE()
    AND TABLE_NAME = 'production_stat_daily'
    AND INDEX_NAME = 'uk_prod_daily'
);
SET @sql := IF(@idx > 0,
  'ALTER TABLE production_stat_daily DROP INDEX uk_prod_daily',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @idx2 := (
  SELECT COUNT(*) FROM information_schema.STATISTICS
  WHERE TABLE_SCHEMA = DATABASE()
    AND TABLE_NAME = 'production_stat_daily'
    AND INDEX_NAME = 'uk_prod_daily'
);
SET @sql := IF(@idx2 = 0,
  'ALTER TABLE production_stat_daily ADD UNIQUE KEY uk_prod_daily (station_code, metric_kind, stat_date, product_type)',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;
