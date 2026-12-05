-- 管理员可操作设备范围（可空）
-- 列已存在时 Duplicate column，迁移器视为成功

ALTER TABLE admin_users
  ADD COLUMN allowed_device_names_json TEXT NULL
    COMMENT '可操作设备名 JSON 数组；空=未配置设备范围' AFTER capabilities_json;
