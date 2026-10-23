-- 大屏控件运行时状态（保养计数/计时等）
CREATE TABLE IF NOT EXISTS big_screen_widget_states (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  screen_id VARCHAR(64) NOT NULL,
  widget_id VARCHAR(128) NOT NULL,
  state_json LONGTEXT NOT NULL,
  updated_at DATETIME(6) NOT NULL,
  UNIQUE KEY uk_bs_widget_state (screen_id, widget_id),
  KEY ix_bs_widget_state_screen (screen_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 保养操作记录
CREATE TABLE IF NOT EXISTS big_screen_maintenance_records (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  screen_id VARCHAR(64) NOT NULL,
  widget_id VARCHAR(128) NOT NULL,
  equipment_key VARCHAR(128) NOT NULL,
  title VARCHAR(200) NOT NULL,
  action_name VARCHAR(64) NOT NULL,
  value_at_action DOUBLE NULL,
  mode VARCHAR(32) NULL,
  operator_name VARCHAR(64) NULL,
  remark VARCHAR(512) NULL,
  image_url VARCHAR(500) NULL,
  created_at DATETIME(6) NOT NULL,
  KEY ix_bs_maint_widget_time (screen_id, widget_id, created_at),
  KEY ix_bs_maint_equip (equipment_key)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
