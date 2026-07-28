-- ----------------------------
-- 2026-07-28 阶段1：组织 + 工单 EAV
-- 请在 MySQL 中手动执行本脚本（可重复执行前请确认表不存在）
-- ----------------------------

CREATE TABLE IF NOT EXISTS `production_lines` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `code` VARCHAR(50) NOT NULL COMMENT '产线编码',
  `name` VARCHAR(100) NOT NULL COMMENT '产线名称',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_code` (`code`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='产线';

CREATE TABLE IF NOT EXISTS `stations` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `production_line_id` BIGINT NOT NULL,
  `code` VARCHAR(50) NOT NULL COMMENT '工位编码',
  `name` VARCHAR(100) NOT NULL COMMENT '工位名称',
  `device_config_id` BIGINT NULL COMMENT '关联 device_configs.id',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_station_code` (`production_line_id`, `code`),
  KEY `idx_station_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工位';

CREATE TABLE IF NOT EXISTS `work_order_types` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL,
  `description` VARCHAR(500) NULL,
  `production_line_id` BIGINT NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wot_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单类型';

CREATE TABLE IF NOT EXISTS `work_order_attr_defs` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_type_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL,
  `attribute_name` VARCHAR(100) NOT NULL,
  `data_type` VARCHAR(50) NOT NULL DEFAULT 'string',
  `is_required` TINYINT(1) NOT NULL DEFAULT 0,
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_wo_type_attr_key` (`work_order_type_id`, `attribute_key`),
  KEY `idx_wo_attr_type` (`work_order_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单属性定义';

CREATE TABLE IF NOT EXISTS `work_orders` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_type_id` BIGINT NOT NULL,
  `order_no` VARCHAR(100) NOT NULL COMMENT '业务/上游工单号',
  `status` VARCHAR(50) NOT NULL DEFAULT 'Released',
  `planned_qty` DECIMAL(18,4) NOT NULL DEFAULT 1,
  `completed_qty` DECIMAL(18,4) NOT NULL DEFAULT 0,
  `product_type_id` BIGINT NULL COMMENT '待产产品类型（工艺匹配）',
  `production_line_id` BIGINT NULL,
  `station_id` BIGINT NULL,
  `planned_start` DATETIME NULL,
  `planned_end` DATETIME NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wo_order_no` (`order_no`),
  KEY `idx_wo_type` (`work_order_type_id`),
  KEY `idx_wo_status` (`status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单实例';

CREATE TABLE IF NOT EXISTS `work_order_attr_values` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_id` BIGINT NOT NULL,
  `attribute_definition_id` BIGINT NOT NULL,
  `attribute_value` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wo_val_order` (`work_order_id`),
  KEY `idx_wo_val_def` (`attribute_definition_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单属性值';
