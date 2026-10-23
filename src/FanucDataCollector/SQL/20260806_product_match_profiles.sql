-- 产品匹配方案（通用：原始值 → 产品）
-- 注意：products.product_code 若已存在可跳过 ALTER

CREATE TABLE IF NOT EXISTS product_match_profiles (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  name VARCHAR(100) NOT NULL,
  description VARCHAR(500) NULL,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  on_multi VARCHAR(20) NOT NULL DEFAULT 'Latest' COMMENT 'Latest/First/Error',
  on_not_found VARCHAR(20) NOT NULL DEFAULT 'AlarmOnly' COMMENT 'AlarmOnly/Reject/Ignore',
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  INDEX idx_pmp_enable (enable)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS product_match_rules (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  profile_id BIGINT NOT NULL,
  source_field VARCHAR(100) NOT NULL DEFAULT 'rawValue' COMMENT 'rawValue / field:xxx / attr:xxx',
  target_field VARCHAR(100) NOT NULL COMMENT 'Product.Code / Product.Name / Product.Id / ProductAttr:key / ProductType.Name',
  operator VARCHAR(20) NOT NULL DEFAULT 'eq',
  priority INT NOT NULL DEFAULT 0,
  enable TINYINT(1) NOT NULL DEFAULT 1,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT fk_pmr_profile FOREIGN KEY (profile_id) REFERENCES product_match_profiles(id) ON DELETE CASCADE,
  INDEX idx_pmr_profile (profile_id, enable, priority)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
