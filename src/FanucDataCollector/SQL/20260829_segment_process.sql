-- 分段工艺库（焊缝缝隙范围匹配 → 两拍：读缝隙缓存 / 请求下发）
-- 可重复执行：CREATE IF NOT EXISTS

CREATE TABLE IF NOT EXISTS segment_process_libraries (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_name VARCHAR(100) NOT NULL COMMENT '所属设备名',
  name VARCHAR(100) NOT NULL COMMENT '库名称',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  priority INT NOT NULL DEFAULT 100 COMMENT '多库时数值越大越优先',
  description VARCHAR(500) NULL,
  max_segments INT NOT NULL DEFAULT 10 COMMENT '前端可配最大段数',
  segment_count_mode VARCHAR(30) NOT NULL DEFAULT 'Fixed' COMMENT 'Fixed | FromSignal',
  segment_count_signal_config_id BIGINT NULL COMMENT 'FromSignal 时读取段数的信号',
  gap_signals_json JSON NULL COMMENT '各段缝隙信号 ID 数组 [id1,id2,...]',
  write_mode VARCHAR(30) NOT NULL DEFAULT 'SlotMap' COMMENT 'SlotMap | BaseStride',
  write_config_json JSON NULL COMMENT '写入配置：槽位表或基址+步进',
  session_ttl_seconds INT NOT NULL DEFAULT 600 COMMENT '待下发会话有效期(秒)',
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  INDEX idx_spl_device (device_name),
  INDEX idx_spl_device_enable (device_name, enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺库（库2）';

CREATE TABLE IF NOT EXISTS segment_process_ranges (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  library_id BIGINT NOT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  sort_order INT NOT NULL DEFAULT 0 COMMENT '越小越靠前；首档用双侧闭区间',
  priority INT NOT NULL DEFAULT 100 COMMENT '多档重叠时越大越优先',
  min_value DOUBLE NOT NULL,
  max_value DOUBLE NOT NULL,
  remark VARCHAR(200) NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  INDEX idx_spr_lib (library_id),
  CONSTRAINT fk_spr_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺库范围行';

CREATE TABLE IF NOT EXISTS segment_process_range_params (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  range_id BIGINT NOT NULL,
  param_name VARCHAR(100) NOT NULL,
  value_text VARCHAR(200) NOT NULL DEFAULT '',
  sort_order INT NOT NULL DEFAULT 0,
  INDEX idx_sprp_range (range_id),
  CONSTRAINT fk_sprp_range FOREIGN KEY (range_id) REFERENCES segment_process_ranges(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='范围行参数块（仅名+值，地址由写入配置决定）';

CREATE TABLE IF NOT EXISTS segment_process_sessions (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_name VARCHAR(100) NOT NULL,
  library_id BIGINT NOT NULL,
  status VARCHAR(30) NOT NULL DEFAULT 'Ready' COMMENT 'Ready | Downloaded | Failed | Expired',
  gaps_json JSON NOT NULL COMMENT '缝隙数组',
  matches_json JSON NULL COMMENT '每段命中结果',
  composed_json JSON NULL COMMENT '待写入命令预览',
  error_message VARCHAR(500) NULL,
  work_order_id BIGINT NULL,
  product_id BIGINT NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  expires_at DATETIME(6) NOT NULL,
  INDEX idx_sps_device_status (device_name, status),
  INDEX idx_sps_expires (expires_at),
  CONSTRAINT fk_sps_lib FOREIGN KEY (library_id) REFERENCES segment_process_libraries(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='分段工艺待下发会话';
