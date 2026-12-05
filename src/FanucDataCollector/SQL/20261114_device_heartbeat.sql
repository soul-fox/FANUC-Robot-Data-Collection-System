-- 设备级心跳：定时向下位写入指定信号（任意设备类型/数据类型；支持固定值或两值交替）

ALTER TABLE device_configs
  ADD COLUMN heartbeat_enable TINYINT(1) NOT NULL DEFAULT 0
    COMMENT '是否启用心跳写入'
    AFTER slot,
  ADD COLUMN heartbeat_interval_ms INT NOT NULL DEFAULT 1000
    COMMENT '心跳周期毫秒（建议 >=200）'
    AFTER heartbeat_enable,
  ADD COLUMN heartbeat_signal_config_id BIGINT NULL
    COMMENT '心跳写入信号 ID（按设备类型对应分表）'
    AFTER heartbeat_interval_ms,
  ADD COLUMN heartbeat_mode VARCHAR(16) NOT NULL DEFAULT 'toggle'
    COMMENT '心跳模式：fixed=固定值 / toggle=两值交替'
    AFTER heartbeat_signal_config_id,
  ADD COLUMN heartbeat_value VARCHAR(64) NULL DEFAULT '1'
    COMMENT '心跳值 A（固定模式唯一值；交替模式的第一值）'
    AFTER heartbeat_mode,
  ADD COLUMN heartbeat_value_alt VARCHAR(64) NULL DEFAULT '0'
    COMMENT '心跳值 B（仅交替模式；与 value 轮流写入）'
    AFTER heartbeat_value;
