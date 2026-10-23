-- 子前端控件运行时状态（计时器/计数器等），按 console_code + widget_id 持久化
-- 可重复执行：CREATE IF NOT EXISTS

CREATE TABLE IF NOT EXISTS sub_frontend_widget_states (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  console_code VARCHAR(64) NOT NULL COMMENT '子前端 code',
  widget_id VARCHAR(128) NOT NULL COMMENT '布局内控件 id',
  state_json LONGTEXT NOT NULL COMMENT '运行态 JSON，如 value/running/lastTickAt',
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  UNIQUE KEY uk_sf_ws_code_widget (console_code, widget_id),
  INDEX idx_sf_ws_code (console_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='子前端控件运行时状态';
