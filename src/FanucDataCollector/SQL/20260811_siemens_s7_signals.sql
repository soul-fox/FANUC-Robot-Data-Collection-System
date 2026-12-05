-- 西门子 S7 信号表 + 设备 rack/slot（可重复执行需自行判断列是否存在）

CREATE TABLE IF NOT EXISTS signal_siemens_configs (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  device_config_id BIGINT NOT NULL,
  signal_name VARCHAR(100) NOT NULL,
  address_type VARCHAR(20) NOT NULL COMMENT 'DB/I/Q/M',
  db_number INT NULL COMMENT '仅 AddressType=DB 时有效',
  start_byte INT NOT NULL DEFAULT 0,
  bit INT NULL COMMENT 'Bool 位号 0-7',
  -- data_type: Bool/Byte/Int/UInt/DInt/UDInt/Real/LReal/String/WString；String/WString 时 length=最大字符数
  data_type VARCHAR(20) NOT NULL DEFAULT 'Bool' COMMENT 'Bool/Byte/Int/UInt/DInt/UDInt/Real/LReal/String/WString',
  address_raw VARCHAR(100) NULL COMMENT '展示用，如 DB1.DBX0.0',
  length INT NOT NULL DEFAULT 1,
  min_value DOUBLE NULL,
  max_value DOUBLE NULL,
  enable_alarm TINYINT(1) NOT NULL DEFAULT 1,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  INDEX idx_s7_device (device_config_id),
  INDEX idx_s7_name (device_config_id, signal_name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- device_configs.rack / slot（SIEMENS_S7 使用）
SET @rack_exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'device_configs' AND COLUMN_NAME = 'rack'
);
SET @sql := IF(@rack_exists = 0,
  'ALTER TABLE device_configs ADD COLUMN rack INT NULL COMMENT ''S7 rack'' AFTER port',
  'SELECT 1');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;

SET @slot_exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'device_configs' AND COLUMN_NAME = 'slot'
);
SET @sql2 := IF(@slot_exists = 0,
  'ALTER TABLE device_configs ADD COLUMN slot INT NULL COMMENT ''S7 slot'' AFTER rack',
  'SELECT 1');
PREPARE stmt2 FROM @sql2; EXECUTE stmt2; DEALLOCATE PREPARE stmt2;
