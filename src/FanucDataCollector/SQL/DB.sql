/*
 Navicat Premium Data Transfer

 Source Server         : localhost_mysql8046
 Source Server Type    : MySQL
 Source Server Version : 80046
 Source Host           : localhost:3306
 Source Schema         : device_collection

 Target Server Type    : MySQL
 Target Server Version : 80046
 File Encoding         : 65001

 Date: 30/06/2026 12:04:50
*/

SET NAMES utf8mb4;
SET FOREIGN_KEY_CHECKS = 0;

-- ----------------------------
-- Table structure for device_configs
-- ----------------------------
DROP TABLE IF EXISTS `device_configs`;
CREATE TABLE `device_configs`  (
  `id` bigint(0) NOT NULL AUTO_INCREMENT,
  `device_type` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL COMMENT 'Éè±¸ÀàĞÍ£ºFANUC / SIEMENS_S7 / MODBUS_TCP µÈ',
  `device_name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `enable` tinyint(1) NULL DEFAULT 1,
  `polling_interval_ms` int(0) NULL DEFAULT 500,
  `ip` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL DEFAULT NULL,
  `port` int(0) NULL DEFAULT NULL,
  `created_at` datetime(0) NULL DEFAULT CURRENT_TIMESTAMP(0),
  `updated_at` datetime(0) NULL DEFAULT CURRENT_TIMESTAMP(0) ON UPDATE CURRENT_TIMESTAMP(0),
  PRIMARY KEY (`id`) USING BTREE
) ENGINE = InnoDB CHARACTER SET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci ROW_FORMAT = Dynamic;

-- ----------------------------
-- Records of device_configs
-- ----------------------------

-- ----------------------------
-- Table structure for signal_fanucconfigs
-- ----------------------------
DROP TABLE IF EXISTS `signal_fanucconfigs`;
CREATE TABLE `signal_fanucconfigs`  (
  `id` bigint(0) NOT NULL AUTO_INCREMENT,
  `device_config_id` bigint(0) NOT NULL,
  `signal_name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `address_type` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL COMMENT 'PR / R / DI / DO',
  `address` int(0) NOT NULL,
  `data_type` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL COMMENT 'INT / REAL / BOOL',
  `length` int(0) NULL DEFAULT 1,
  `min_value` double NULL DEFAULT NULL,
  `max_value` double NULL DEFAULT NULL,
  `enable_alarm` tinyint(1) NULL DEFAULT 1,
  `created_at` datetime(0) NULL DEFAULT CURRENT_TIMESTAMP(0),
  PRIMARY KEY (`id`) USING BTREE,
  INDEX `device_config_id`(`device_config_id`) USING BTREE,
  CONSTRAINT `signal_fanucconfigs_ibfk_1` FOREIGN KEY (`device_config_id`) REFERENCES `device_configs` (`id`) ON DELETE CASCADE ON UPDATE RESTRICT
) ENGINE = InnoDB CHARACTER SET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci ROW_FORMAT = Dynamic;

-- ----------------------------
-- Records of signal_fanucconfigs
-- ----------------------------

SET FOREIGN_KEY_CHECKS = 1;




-- ----------------------------
-- ´´½¨ÊÂ¼ş´¥·¢¹æÔòÅäÖÃ±í
-- ----------------------------
CREATE TABLE `trigger_rules` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  -- Í¨ÓÃÉè¼Æ£ºÖ§³Ö¶àÖÖÉè±¸
  `device_type` VARCHAR(50) NOT NULL COMMENT 'Éè±¸ÀàĞÍ£ºFANUC / SIEMENS_S7 / MODBUS_TCP µÈ',
  `signal_config_id` BIGINT NOT NULL COMMENT '¹ØÁª¶ÔÓ¦Éè±¸µÄĞÅºÅÅäÖÃ±íID£¨Èç signal_fanucconfigs.id£©',
  
  `enable_trigger` TINYINT(1) NOT NULL DEFAULT 1 COMMENT 'ÊÇ·ñÆôÓÃ¸Ã´¥·¢¹æÔò',
  
  `trigger_condition` VARCHAR(50) NOT NULL DEFAULT 'RisingEdge' 
      COMMENT '´¥·¢Ìõ¼ş£ºRisingEdge¡¢FallingEdge¡¢ValueChanged¡¢Equals',
  `trigger_value` VARCHAR(50) NULL COMMENT '´¥·¢Öµ£¨µ± trigger_condition Îª Equals Ê±Ê¹ÓÃ£©',
  
  `record_signals` JSON NULL COMMENT '»á»°ÆÚ¼äĞèÒª¶îÍâ¼ÇÂ¼µÄĞÅºÅIDÁĞ±í£¨JSONÊı×é£©',
  `session_timeout_seconds` INT NOT NULL DEFAULT 300 COMMENT '»á»°³¬Ê±Ê±¼ä£¨Ãë£©',
  
  `description` VARCHAR(200) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  KEY `idx_device_signal` (`device_type`, `signal_config_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='ÊÂ¼ş´¥·¢¹æÔòÅäÖÃ±í£¨Ö§³Ö¶àÉè±¸£©';



-- ----------------------------
-- ´´½¨Éú²úÑ­»·»á»°Ö÷±í
-- ----------------------------
CREATE TABLE `production_cycle_sessions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  `session_id` VARCHAR(64) NOT NULL UNIQUE COMMENT 'È«¾ÖÎ¨Ò»»á»°ID£¨GUID£©',
  
  -- ¹ØÁªÉè±¸Ö÷±í
  `device_config_id` BIGINT NOT NULL COMMENT '¹ØÁª device_configs.id',
  `device_name` VARCHAR(100) NOT NULL COMMENT 'Éè±¸Ãû³Æ£¨ÈßÓà´æ´¢£¬·½±ã²éÑ¯£©',
  
  `line_name` VARCHAR(100) NULL COMMENT '²úÏßÃû³Æ',
  
  `start_trigger_type` VARCHAR(30) NOT NULL COMMENT 'Signal / BusinessEvent',
  `start_trigger_signal` VARCHAR(100) NULL COMMENT '´¥·¢»á»°¿ªÊ¼µÄĞÅºÅÃû³Æ',
  `start_trigger_event` VARCHAR(100) NULL COMMENT '´¥·¢»á»°¿ªÊ¼µÄÒµÎñÊÂ¼ş£¨Èç¹¤µ¥ÏÂ·¢¡¢ÉÏÁÏÍê³É£©',
  
  `start_time` DATETIME NOT NULL,
  `end_time` DATETIME NULL,
  `status` VARCHAR(20) NOT NULL DEFAULT 'Running' 
      COMMENT 'Running / Finished / Timeout / Aborted / Recovered',
  
  `timeout_seconds` INT NOT NULL DEFAULT 86400 COMMENT '»á»°³¬Ê±Ê±¼ä£¨Ãë£©',
  
  `recovery_count` INT NOT NULL DEFAULT 0 COMMENT '·şÎñÖØÆô»Ö¸´´ÎÊı',
  `last_recovered_time` DATETIME NULL COMMENT '×îºóÒ»´Î»Ö¸´Ê±¼ä',
  
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_session_id` (`session_id`),
  KEY `idx_device_config_id` (`device_config_id`),
  KEY `idx_device_name` (`device_name`),
  KEY `idx_status` (`status`),
  
  CONSTRAINT `fk_production_cycle_sessions_device_config` 
      FOREIGN KEY (`device_config_id`) 
      REFERENCES `device_configs` (`id`) 
      ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Éú²úÑ­»·»á»°Ö÷±í';



-- ----------------------------
-- ´´½¨Éú²úÑ­»·ÊÂ¼ş¿ìÕÕ±í
-- ----------------------------
CREATE TABLE `event_snapshots` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  `session_id` VARCHAR(64) NOT NULL COMMENT '¹ØÁª production_cycle_sessions.session_id',
  
  -- Ö§³Ö¶àÉè±¸À©Õ¹
  `device_type` VARCHAR(50) NULL COMMENT 'Éè±¸ÀàĞÍ£ºFANUC / SIEMENS_S7 / MODBUS_TCP µÈ',
  `signal_config_id` BIGINT NULL COMMENT '¶ÔÓ¦Éè±¸ĞÅºÅÅäÖÃ±íµÄID',
  
  `snapshot_type` VARCHAR(30) NOT NULL DEFAULT 'Instant' 
      COMMENT 'Instant£¨Ë²Ê±ÊÂ¼ş£© / RecordingWindow£¨¹ı³Ì¼ÇÂ¼´°¿Ú£©',
  
  `event_type` VARCHAR(50) NOT NULL COMMENT 'ÊÂ¼şÀàĞÍ£ºWeldingStart¡¢WeldingEnd¡¢Alarm¡¢SafetyLimitExceeded¡¢ProcessRecording µÈ',
  
  `trigger_signal_name` VARCHAR(100) NULL COMMENT '´¥·¢¸ÃÊÂ¼şµÄĞÅºÅÃû³Æ',
  
  `start_timestamp` DATETIME NOT NULL COMMENT 'ÊÂ¼ş/´°¿Ú¿ªÊ¼Ê±¼ä',
  `end_timestamp` DATETIME NULL COMMENT 'RecordingWindow ½áÊøÊ±¼ä',
  `duration_seconds` INT NULL COMMENT 'RecordingWindow ³ÖĞøÊ±³¤£¨Ãë£©',
  
  `snapshot_data` JSON NULL COMMENT '¼ÇÂ¼µÄ¹Ø¼üÊı¾İ£¨µçÁ÷¡¢µçÑ¹¡¢±¨¾¯´úÂëµÈ£¬RecordingWindow ½áÊøºó»ã×ÜĞ´Èë£©',
  
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  KEY `idx_session_id` (`session_id`),
  KEY `idx_snapshot_type` (`snapshot_type`),
  KEY `idx_event_type` (`event_type`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Éú²úÑ­»·ÖĞµÄÊÂ¼ş¿ìÕÕ±í£¨Ö§³ÖË²Ê±ÊÂ¼şºÍ¹ı³Ì¼ÇÂ¼´°¿Ú£©';


-- ----------------------------
-- ¸üĞÂtrigge_rules±í£¬Ôö¼Ó×Ö¶Î
-- ----------------------------
ALTER TABLE `trigger_rules` 
ADD COLUMN `rule_purpose` VARCHAR(30) NOT NULL DEFAULT 'MainSession' 
COMMENT 'MainSession£¨Æô¶¯Ö÷»á»°£© / EventSnapshot£¨¼ÇÂ¼ÊÂ¼ş¿ìÕÕ£©' AFTER `enable_trigger`;



-- ----------------------------
-- ¸üĞÂtrigge_rules±í£¬Ôö¼Ó×Ö¶Î
-- ----------------------------
ALTER TABLE `trigger_rules` 
ADD COLUMN `trigger_operator` VARCHAR(20) NULL 
COMMENT 'GreaterThan, LessThan, Equals, Between, RisingEdge, FallingEdge µÈ' AFTER `rule_purpose`,
ADD COLUMN `trigger_threshold` VARCHAR(100) NULL 
COMMENT '´¥·¢ãĞÖµ£¨ÅäºÏ trigger_operator Ê¹ÓÃ£©' AFTER `trigger_operator`;



-- 2026Äê7ÔÂ9ÈÕĞÂÔö²úÆ·Ïà¹Ø±í½á¹¹£¬ÓÃÓÚÖ§³Ö²»Í¬²úÏßµÄ²úÆ·ÀàĞÍ¶¨Òå£¬²úÆ·ÊôĞÔ¶¨Òå£¬ÒÔ¼°¾ßÌå²úÆ·ÊµÀıºÍÊôĞÔÖµµÄ´æ´¢
-- ----------------------------
-- ²úÆ·ÀàĞÍ¶¨Òå£¨²»Í¬²úÏß¿É×Ô¶¨Òå²úÆ·½á¹¹£©
-- ----------------------------
CREATE TABLE `product_types` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL COMMENT '²úÆ·ÀàĞÍÃû³Æ£¨Èç£ºº¸½Ó¹¤¼ş¡¢×é×°¼ş£©',
  `description` VARCHAR(500) NULL,
  `line_name` VARCHAR(100) NULL COMMENT 'ËùÊô²úÏß',
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='²úÆ·ÀàĞÍ¶¨Òå±í';

-- ----------------------------
-- ²úÆ·ÊôĞÔ¶¨Òå£¨¸Ã²úÆ·ÀàĞÍ°üº¬ÄÄĞ©¿ÉÅäÖÃÊôĞÔ£©
-- ----------------------------
CREATE TABLE `product_attribute_definitions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `product_type_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL COMMENT 'ÊôĞÔKey£¨Èç£ºbatch_no, model, weld_seam_no£©',
  `attribute_name` VARCHAR(100) NOT NULL COMMENT 'ÊôĞÔÖĞÎÄÃû³Æ',
  `data_type` VARCHAR(50) NOT NULL DEFAULT 'string' COMMENT 'string/int/decimal/datetime',
  `is_required` TINYINT(1) NOT NULL DEFAULT 0,
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_product_type` (`product_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='²úÆ·ÊôĞÔ¶¨Òå±í';

-- ----------------------------
-- ²úÆ·ÊµÀı£¨¾ßÌåµÄÒ»´ÎÉú²ú¹¤¼ş£©
-- ----------------------------
CREATE TABLE `products` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `product_type_id` BIGINT NOT NULL,
  `product_code` VARCHAR(100) NULL COMMENT 'ÒµÎñÎ¨Ò»±àÂë£¨¿ÉÑ¡£©',
  `status` VARCHAR(50) NOT NULL DEFAULT 'Running',
  `start_time` DATETIME NULL,
  `end_time` DATETIME NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_product_type` (`product_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='²úÆ·ÊµÀı±í';
 
-- ----------------------------
-- ²úÆ·µÄ¶¯Ì¬ÊôĞÔÖµ
-- ----------------------------
CREATE TABLE `product_attribute_values` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `product_id` BIGINT NOT NULL,
  `attribute_definition_id` BIGINT NOT NULL,
  `attribute_value` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_product` (`product_id`),
  KEY `idx_definition` (`attribute_definition_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='²úÆ·ÊôĞÔÖµ±í';



-- ----------------------------
-- Îª production_cycle_sessions Ôö¼Ó product_id
-- ----------------------------
ALTER TABLE `production_cycle_sessions` 
ADD COLUMN `product_id` BIGINT NULL AFTER `device_config_id`,
ADD INDEX `idx_product_id` (`product_id`);

-- ----------------------------
-- Îª event_snapshots Ôö¼Ó product_id
-- ----------------------------
ALTER TABLE `event_snapshots` 
ADD COLUMN `product_id` BIGINT NULL AFTER `signal_config_id`,
ADD INDEX `idx_product_id` (`product_id`);


-- ----------------------------
-- À©Õ¹ trigger_rules ±í
-- ----------------------------
ALTER TABLE `trigger_rules`
ADD COLUMN `product_acquisition_strategy` JSON NULL
COMMENT '²úÆ·»ñÈ¡²ßÂÔÅäÖÃ£¨JSON£©'
AFTER `record_signals`;

ALTER TABLE `trigger_rules`
ADD COLUMN `parameter_mapping` JSON NULL
COMMENT '²ÎÊıÓ³ÉäÅäÖÃ£¨´Ó»úÆ÷ÈË¶ÁÈ¡ÄÄĞ©¼Ä´æÆ÷£©'
AFTER `product_acquisition_strategy`;





-- ----------------------------
-- À©Õ¹ trigger_rules ±í
-- ----------------------------
ALTER TABLE trigger_rules ADD COLUMN alarm_config TEXT;





-- ============================
-- 2026-07-28 é˜¶æ®µ1ï¼šç»„ç»‡ + å·¥å• EAVï¼ˆè¯¦è§ 20260728_stage1_work_orders.sqlï¼‰
-- ============================

-- ----------------------------
-- 2026-07-28 é—ƒèˆµî†Œ1é”›æ°±ç²ç¼?+ å®¸ãƒ¥å´Ÿ EAV
-- ç’‡å³°æ¹ª MySQL æ¶“î…Ÿå¢œé”ã„¦å¢½ç›å±¾æ¹°é‘´æ°­æ¹°é”›å å½²é–²å¶…î˜²éµÑ†î”‘é“å¶ˆî‡¬çº­î†¿î…»ç›ã„¤ç¬‰ç€›æ¨ºæ¹ªé”›?
-- ----------------------------

CREATE TABLE IF NOT EXISTS `production_lines` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `code` VARCHAR(50) NOT NULL COMMENT 'æµœÑ…åšç¼‚æ «çˆœ',
  `name` VARCHAR(100) NOT NULL COMMENT 'æµœÑ…åšéšå¶‡Ğ',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_code` (`code`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='æµœÑ…åš';

CREATE TABLE IF NOT EXISTS `stations` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `production_line_id` BIGINT NOT NULL,
  `code` VARCHAR(50) NOT NULL COMMENT 'å®¸ãƒ¤ç¶…ç¼‚æ «çˆœ',
  `name` VARCHAR(100) NOT NULL COMMENT 'å®¸ãƒ¤ç¶…éšå¶‡Ğ',
  `device_config_id` BIGINT NULL COMMENT 'éå® ä»ˆ device_configs.id',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_station_code` (`production_line_id`, `code`),
  KEY `idx_station_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¤ç¶…';

CREATE TABLE IF NOT EXISTS `work_order_types` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL,
  `description` VARCHAR(500) NULL,
  `production_line_id` BIGINT NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wot_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¥å´Ÿç»«è¯²ç€·';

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¥å´Ÿçç‚´â‚¬Ñƒç•¾æ¶”?;

CREATE TABLE IF NOT EXISTS `work_orders` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_type_id` BIGINT NOT NULL,
  `order_no` VARCHAR(100) NOT NULL COMMENT 'æ¶“æ°¬å§Ÿ/æ¶“å©ƒçˆ¶å®¸ãƒ¥å´Ÿé™?,
  `status` VARCHAR(50) NOT NULL DEFAULT 'Released',
  `planned_qty` DECIMAL(18,4) NOT NULL DEFAULT 1,
  `completed_qty` DECIMAL(18,4) NOT NULL DEFAULT 0,
  `product_type_id` BIGINT NULL COMMENT 'å¯°å‘¬éª‡æµœÑƒæ§ç»«è¯²ç€·é”›å ä¼é‘¹å“„å°®é–°å¶ç´š',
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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¥å´Ÿç€¹ç‚°ç·¥';

CREATE TABLE IF NOT EXISTS `work_order_attr_values` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_id` BIGINT NOT NULL,
  `attribute_definition_id` BIGINT NOT NULL,
  `attribute_value` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wo_val_order` (`work_order_id`),
  KEY `idx_wo_val_def` (`attribute_definition_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¥å´Ÿçç‚´â‚¬Ñƒâ‚¬?;

-- ----------------------------
-- 2026-07-28 é—ƒèˆµî†Œ2é”›æ°¬ä¼é‘¹æ´ªå¤é‚?+ é–å½’å¤é‰â€²æ¬¢ + é™å‚›æšŸæ¤¤?+ æ¶“å¬ªå½‚ç€¹Â¤î…¸
-- ç’‡å³°æ¹ª MySQL æ¶“î…Ÿå¢œé”ã„¦å¢½ç›å±¾æ¹°é‘´æ°­æ¹°
-- ----------------------------

CREATE TABLE IF NOT EXISTS `process_recipes` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL COMMENT 'é–°å¶†æŸŸéšå¶‡Ğ',
  `product_type_id` BIGINT NOT NULL COMMENT 'é–å½’å¤æµœÑƒæ§ç»«è¯²ç€·',
  `version` INT NOT NULL DEFAULT 1 COMMENT 'é—å Ÿæ¹°é™?,
  `priority` INT NOT NULL DEFAULT 0 COMMENT 'æµ¼æ¨ºå›ç»¾Ñç´ç“’å©‚ã‡ç“’å©ç´­é?,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_recipe_product_type` (`product_type_id`),
  KEY `idx_recipe_enable` (`enable`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¨å£“é–°å¶†æŸŸ';

CREATE TABLE IF NOT EXISTS `recipe_match_conditions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL COMMENT 'ç€µç‘°ç°² product_attribute_definitions.attribute_key',
  `match_operator` VARCHAR(20) NOT NULL DEFAULT 'eq' COMMENT 'eq/ne/in',
  `attribute_value` VARCHAR(500) NOT NULL COMMENT 'éˆç†¸æ¹œéŠç¡·ç´±in éƒå •â‚¬æ¥€å½¿é’å—›æ®§',
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rmc_recipe` (`recipe_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¨å£“é–°å¶†æŸŸé–å½’å¤é‰â€²æ¬¢';

CREATE TABLE IF NOT EXISTS `recipe_parameters` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `signal_config_id` BIGINT NOT NULL COMMENT 'æ·‡â€³å½¿é–°å¶‡ç–† IDé”›å ç¶‹é“å¶„è´Ÿ signal_fanucconfigs.idé”›?,
  `value_text` VARCHAR(500) NOT NULL COMMENT 'éæ¬å†éŠå…¼æƒéˆ?,
  `sort_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rp_recipe` (`recipe_id`),
  KEY `idx_rp_signal` (`signal_config_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¨å£“é–°å¶†æŸŸé™å‚›æšŸæ¤¤?;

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¨å£“æ¶“å¬ªå½‚æµ è¯²å§Ÿ';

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='å®¸ãƒ¨å£“æ¶“å¬ªå½‚æµ è¯²å§Ÿé„åº£ç²';

