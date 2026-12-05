-- 管理员权限位列（可空 = 兼容旧版）
-- 列已存在时 Duplicate column，迁移器视为成功

ALTER TABLE admin_users
  ADD COLUMN capabilities_json TEXT NULL
    COMMENT '权限位 JSON 数组，如 ["config.write","robot.write"]；空=兼容旧 AllowedPages' AFTER allowed_pages_json;
