-- 已执行过 20261114_device_heartbeat.sql（旧版仅 4 列）时，补交替模式字段
-- 若列已存在会报错，可忽略对应语句

ALTER TABLE device_configs
  ADD COLUMN heartbeat_mode VARCHAR(16) NOT NULL DEFAULT 'toggle'
    COMMENT '心跳模式：fixed=固定值 / toggle=两值交替'
    AFTER heartbeat_signal_config_id;

ALTER TABLE device_configs
  ADD COLUMN heartbeat_value_alt VARCHAR(64) NULL DEFAULT '0'
    COMMENT '心跳值 B（仅交替模式；与 value 轮流写入）'
    AFTER heartbeat_value;

-- 已有启用心跳的设备默认改为交替（1/0），更符合保活语义
UPDATE device_configs
SET heartbeat_mode = 'toggle',
    heartbeat_value = IFNULL(NULLIF(TRIM(heartbeat_value), ''), '1'),
    heartbeat_value_alt = IFNULL(heartbeat_value_alt, '0')
WHERE heartbeat_enable = 1;
