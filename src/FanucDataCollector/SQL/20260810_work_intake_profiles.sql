-- 工单入口配置：通道 + 设备范围 + 产品匹配方案
-- 首次安装执行；可重复执行需自行判断表是否已存在

CREATE TABLE IF NOT EXISTS work_intake_profiles (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  name VARCHAR(100) NOT NULL,
  channel_type VARCHAR(30) NOT NULL DEFAULT 'DeviceSignal' COMMENT 'PushApi/PullApi/FileImport/DeviceSignal',
  production_line_id BIGINT NULL,
  device_name VARCHAR(100) NULL COMMENT '设备范围：与 station_id 至少填其一',
  station_id BIGINT NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  import_mapping_id BIGINT NULL COMMENT '关联 work_order_import_profiles.id',
  signal_config_id BIGINT NULL COMMENT 'DeviceSignal 通道绑定的信号配置 ID',
  product_match_profile_id BIGINT NULL COMMENT '关联 product_match_profiles.id',
  recipe_match_profile_id BIGINT NULL COMMENT '工艺模板 process_recipes.id（Template；取值方案组）',
  pull_config_json LONGTEXT NULL COMMENT '预留：Pull 适配器 JSON',
  download_on_match TINYINT(1) NOT NULL DEFAULT 1 COMMENT '匹配成功后是否按设备范围下发工艺',
  description VARCHAR(500) NULL,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  INDEX idx_wip_enable (enable),
  INDEX idx_wip_channel (channel_type, enable),
  INDEX idx_wip_device (device_name),
  INDEX idx_wip_station (station_id),
  INDEX idx_wip_signal (signal_config_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
