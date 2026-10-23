-- 大屏过程记录（开窗会话 + 采样点）
CREATE TABLE IF NOT EXISTS big_screen_record_sessions (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  screen_id VARCHAR(64) NOT NULL,
  screen_code VARCHAR(64) NOT NULL DEFAULT '',
  widget_id VARCHAR(128) NOT NULL,
  status VARCHAR(16) NOT NULL,
  start_at DATETIME(6) NOT NULL,
  end_at DATETIME(6) NULL,
  duration_ms INT NOT NULL DEFAULT 0,
  close_reason VARCHAR(32) NOT NULL DEFAULT '',
  sample_count INT NOT NULL DEFAULT 0,
  avg_json LONGTEXT NULL,
  last_json LONGTEXT NULL,
  sample_mode VARCHAR(32) NOT NULL DEFAULT 'continuous',
  sample_delay_ms INT NOT NULL DEFAULT 0,
  created_at DATETIME(6) NOT NULL,
  KEY ix_bs_rec_widget_time (screen_id, widget_id, start_at),
  KEY ix_bs_rec_status (status)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS big_screen_record_samples (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  session_id BIGINT NOT NULL,
  sampled_at DATETIME(6) NOT NULL,
  elapsed_ms INT NOT NULL DEFAULT 0,
  device_name VARCHAR(128) NOT NULL,
  signal_name VARCHAR(128) NOT NULL,
  numeric_value DOUBLE NULL,
  raw_value VARCHAR(256) NULL,
  KEY ix_bs_rec_sample_session (session_id, elapsed_ms),
  KEY ix_bs_rec_sample_sig (session_id, device_name, signal_name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
