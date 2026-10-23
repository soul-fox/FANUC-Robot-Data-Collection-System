-- 数据大屏：产量/点检/日志 + 大屏布局持久化
-- 可重复执行

CREATE TABLE IF NOT EXISTS production_stat_daily (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  station_code VARCHAR(64) NOT NULL COMMENT '工位/产线编码',
  metric_kind VARCHAR(32) NOT NULL DEFAULT 'output' COMMENT 'output|weld|cycle|custom',
  stat_date DATE NOT NULL,
  qty DECIMAL(18,3) NOT NULL DEFAULT 0,
  ok_qty DECIMAL(18,3) NULL,
  cycle_sec DECIMAL(12,3) NULL,
  weld_len_m DECIMAL(12,3) NULL,
  extra_json LONGTEXT NULL,
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  UNIQUE KEY uk_prod_daily (station_code, metric_kind, stat_date),
  INDEX idx_prod_date (stat_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='日产量/焊接/节拍汇总';

CREATE TABLE IF NOT EXISTS big_screen_inspection_records (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  checklist_id VARCHAR(128) NOT NULL,
  item_id VARCHAR(128) NOT NULL,
  operator_name VARCHAR(64) NULL,
  confirmed TINYINT(1) NOT NULL DEFAULT 1,
  confirmed_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  remark VARCHAR(512) NULL,
  INDEX idx_insp_checklist (checklist_id, confirmed_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='大屏点检确认记录';

CREATE TABLE IF NOT EXISTS big_screen_action_logs (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  screen_id VARCHAR(64) NULL,
  operator_name VARCHAR(64) NULL,
  action_name VARCHAR(128) NOT NULL,
  detail_text VARCHAR(512) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_bs_log_time (created_at),
  INDEX idx_bs_log_screen (screen_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='大屏操作日志';

CREATE TABLE IF NOT EXISTS big_screens (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  code VARCHAR(64) NOT NULL COMMENT '大屏编码',
  name VARCHAR(100) NOT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  design_width INT NOT NULL DEFAULT 1920,
  design_height INT NOT NULL DEFAULT 1080,
  background VARCHAR(1000) NULL,
  scale_mode VARCHAR(20) NOT NULL DEFAULT 'stretch',
  layout_json LONGTEXT NOT NULL COMMENT 'widgets 等 JSON',
  description VARCHAR(500) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  UNIQUE KEY uk_big_screen_code (code),
  INDEX idx_big_screen_enable (enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='数据大屏布局配置';
