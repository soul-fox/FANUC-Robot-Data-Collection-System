-- ----------------------------
-- 2026-07-28 阶段2：工艺配方 + 匹配条件 + 参数项 + 下发审计
-- 请在 MySQL 中手动执行本脚本
-- ----------------------------

CREATE TABLE IF NOT EXISTS `process_recipes` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL COMMENT '配方名称',
  `product_type_id` BIGINT NOT NULL COMMENT '匹配产品类型',
  `recipe_kind` VARCHAR(20) NOT NULL DEFAULT 'Template' COMMENT 'Template=通用 / Specific=特定',
  `parent_recipe_id` BIGINT NULL COMMENT '特定配方继承的通用配方 ID',
  `version` INT NOT NULL DEFAULT 1 COMMENT '版本号',
  `priority` INT NOT NULL DEFAULT 0 COMMENT '优先级，越大越优先',
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_recipe_product_type` (`product_type_id`),
  KEY `idx_recipe_enable` (`enable`),
  KEY `idx_recipe_kind` (`recipe_kind`),
  KEY `idx_recipe_parent` (`parent_recipe_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺配方';

CREATE TABLE IF NOT EXISTS `recipe_match_conditions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL COMMENT '对应 product_attribute_definitions.attribute_key',
  `match_operator` VARCHAR(20) NOT NULL DEFAULT 'eq' COMMENT 'eq/ne/in',
  `attribute_value` VARCHAR(500) NOT NULL COMMENT '期望值；in 时逗号分隔',
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rmc_recipe` (`recipe_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺配方匹配条件';

CREATE TABLE IF NOT EXISTS `recipe_parameters` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `source_parameter_id` BIGINT NULL COMMENT '覆盖的通用配方参数 ID',
  `signal_config_id` BIGINT NULL COMMENT '可选：信号配置 ID；空表示自定义地址',
  `device_name` VARCHAR(100) NULL COMMENT '自定义/冗余设备名',
  `address_type` VARCHAR(50) NULL COMMENT '自定义地址类型 R/DI/DO/...',
  `address` INT NULL COMMENT '自定义地址编号',
  `signal_label` VARCHAR(100) NULL COMMENT '可选显示名',
  `value_text` VARCHAR(500) NOT NULL COMMENT '写入值文本',
  `sort_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rp_recipe` (`recipe_id`),
  KEY `idx_rp_signal` (`signal_config_id`),
  KEY `idx_rp_source` (`source_parameter_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺配方参数项';

CREATE TABLE IF NOT EXISTS `recipe_download_tasks` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NULL,
  `trigger_source` VARCHAR(50) NOT NULL DEFAULT 'manual' COMMENT 'manual/work_order/start/rule',
  `work_order_id` BIGINT NULL,
  `product_type_id` BIGINT NULL,
  `status` VARCHAR(50) NOT NULL DEFAULT 'Pending' COMMENT 'Pending/Running/Succeeded/PartialFailed/Failed',
  `failure_strategy` VARCHAR(50) NOT NULL DEFAULT 'AlarmOnly' COMMENT 'AlarmOnly/Interlock',
  `operator` VARCHAR(64) NULL,
  `reason` VARCHAR(256) NULL,
  `message` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `completed_at` DATETIME NULL,
  PRIMARY KEY (`id`),
  KEY `idx_rdt_recipe` (`recipe_id`),
  KEY `idx_rdt_wo` (`work_order_id`),
  KEY `idx_rdt_status` (`status`),
  KEY `idx_rdt_created` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺下发任务';

CREATE TABLE IF NOT EXISTS `recipe_download_task_items` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `task_id` BIGINT NOT NULL,
  `signal_config_id` BIGINT NOT NULL,
  `device_name` VARCHAR(100) NOT NULL,
  `device_type` VARCHAR(50) NULL,
  `address_type` VARCHAR(50) NOT NULL,
  `address` INT NOT NULL,
  `intended_value` VARCHAR(500) NOT NULL,
  `success` TINYINT(1) NOT NULL DEFAULT 0,
  `message` VARCHAR(500) NULL,
  `error_code` VARCHAR(50) NULL,
  `client_tag` VARCHAR(128) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rdti_task` (`task_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工艺下发任务明细';
