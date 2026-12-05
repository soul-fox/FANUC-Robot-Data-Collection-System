-- 总后台管理员 / 使用用户（固定一个超管，使用用户按一级菜单授权）

CREATE TABLE IF NOT EXISTS admin_users (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  username VARCHAR(64) NOT NULL,
  password_hash VARCHAR(256) NOT NULL,
  display_name VARCHAR(100) NULL,
  is_super_admin TINYINT(1) NOT NULL DEFAULT 0 COMMENT '固定唯一超管',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  allowed_pages_json TEXT NULL COMMENT '使用用户一级菜单权限 JSON 数组，超管忽略',
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  UNIQUE KEY uk_admin_users_username (username),
  KEY idx_admin_users_enable (enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='总后台登录用户';
