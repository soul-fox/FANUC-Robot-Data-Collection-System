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
  `device_type` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL COMMENT '设备类型：FANUC / SIEMENS_S7 / MODBUS_TCP 等',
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
-- 创建事件触发规则配置表
-- ----------------------------
CREATE TABLE `trigger_rules` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  -- 通用设计：支持多种设备
  `device_type` VARCHAR(50) NOT NULL COMMENT '设备类型：FANUC / SIEMENS_S7 / MODBUS_TCP 等',
  `signal_config_id` BIGINT NOT NULL COMMENT '关联对应设备的信号配置表ID（如 signal_fanucconfigs.id）',
  
  `enable_trigger` TINYINT(1) NOT NULL DEFAULT 1 COMMENT '是否启用该触发规则',
  
  `trigger_condition` VARCHAR(50) NOT NULL DEFAULT 'RisingEdge' 
      COMMENT '触发条件：RisingEdge、FallingEdge、ValueChanged、Equals',
  `trigger_value` VARCHAR(50) NULL COMMENT '触发值（当 trigger_condition 为 Equals 时使用）',
  
  `record_signals` JSON NULL COMMENT '会话期间需要额外记录的信号ID列表（JSON数组）',
  `session_timeout_seconds` INT NOT NULL DEFAULT 300 COMMENT '会话超时时间（秒）',
  
  `description` VARCHAR(200) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  KEY `idx_device_signal` (`device_type`, `signal_config_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='事件触发规则配置表（支持多设备）';



-- ----------------------------
-- 创建生产循环会话主表
-- ----------------------------
CREATE TABLE `production_cycle_sessions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  `session_id` VARCHAR(64) NOT NULL UNIQUE COMMENT '全局唯一会话ID（GUID）',
  
  -- 关联设备主表
  `device_config_id` BIGINT NOT NULL COMMENT '关联 device_configs.id',
  `device_name` VARCHAR(100) NOT NULL COMMENT '设备名称（冗余存储，方便查询）',
  
  `line_name` VARCHAR(100) NULL COMMENT '产线名称',
  
  `start_trigger_type` VARCHAR(30) NOT NULL COMMENT 'Signal / BusinessEvent',
  `start_trigger_signal` VARCHAR(100) NULL COMMENT '触发会话开始的信号名称',
  `start_trigger_event` VARCHAR(100) NULL COMMENT '触发会话开始的业务事件（如工单下发、上料完成）',
  
  `start_time` DATETIME NOT NULL,
  `end_time` DATETIME NULL,
  `status` VARCHAR(20) NOT NULL DEFAULT 'Running' 
      COMMENT 'Running / Finished / Timeout / Aborted / Recovered',
  
  `timeout_seconds` INT NOT NULL DEFAULT 86400 COMMENT '会话超时时间（秒）',
  
  `recovery_count` INT NOT NULL DEFAULT 0 COMMENT '服务重启恢复次数',
  `last_recovered_time` DATETIME NULL COMMENT '最后一次恢复时间',
  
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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='生产循环会话主表';



-- ----------------------------
-- 创建生产循环事件快照表
-- ----------------------------
CREATE TABLE `event_snapshots` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  `session_id` VARCHAR(64) NOT NULL COMMENT '关联 production_cycle_sessions.session_id',
  
  -- 支持多设备扩展
  `device_type` VARCHAR(50) NULL COMMENT '设备类型：FANUC / SIEMENS_S7 / MODBUS_TCP 等',
  `signal_config_id` BIGINT NULL COMMENT '对应设备信号配置表的ID',
  
  `snapshot_type` VARCHAR(30) NOT NULL DEFAULT 'Instant' 
      COMMENT 'Instant（瞬时事件） / RecordingWindow（过程记录窗口）',
  
  `event_type` VARCHAR(50) NOT NULL COMMENT '事件类型：WeldingStart、WeldingEnd、Alarm、SafetyLimitExceeded、ProcessRecording 等',
  
  `trigger_signal_name` VARCHAR(100) NULL COMMENT '触发该事件的信号名称',
  
  `start_timestamp` DATETIME NOT NULL COMMENT '事件/窗口开始时间',
  `end_timestamp` DATETIME NULL COMMENT 'RecordingWindow 结束时间',
  `duration_seconds` INT NULL COMMENT 'RecordingWindow 持续时长（秒）',
  
  `snapshot_data` JSON NULL COMMENT '记录的关键数据（电流、电压、报警代码等，RecordingWindow 结束后汇总写入）',
  
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  KEY `idx_session_id` (`session_id`),
  KEY `idx_snapshot_type` (`snapshot_type`),
  KEY `idx_event_type` (`event_type`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='生产循环中的事件快照表（支持瞬时事件和过程记录窗口）';


-- ----------------------------
-- 更新trigge_rules表，增加字段
-- ----------------------------
ALTER TABLE `trigger_rules` 
ADD COLUMN `rule_purpose` VARCHAR(30) NOT NULL DEFAULT 'MainSession' 
COMMENT 'MainSession（启动主会话） / EventSnapshot（记录事件快照）' AFTER `enable_trigger`;



-- ----------------------------
-- 更新trigge_rules表，增加字段
-- ----------------------------
ALTER TABLE `trigger_rules` 
ADD COLUMN `trigger_operator` VARCHAR(20) NULL 
COMMENT 'GreaterThan, LessThan, Equals, Between, RisingEdge, FallingEdge 等' AFTER `rule_purpose`,
ADD COLUMN `trigger_threshold` VARCHAR(100) NULL 
COMMENT '触发阈值（配合 trigger_operator 使用）' AFTER `trigger_operator`;



-- 2026年7月9日新增产品相关表结构，用于支持不同产线的产品类型定义，产品属性定义，以及具体产品实例和属性值的存储
-- ----------------------------
-- 产品类型定义（不同产线可自定义产品结构）
-- ----------------------------
CREATE TABLE `product_types` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL COMMENT '产品类型名称（如：焊接工件、组装件）',
  `description` VARCHAR(500) NULL,
  `line_name` VARCHAR(100) NULL COMMENT '所属产线',
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='产品类型定义表';

-- ----------------------------
-- 产品属性定义（该产品类型包含哪些可配置属性）
-- ----------------------------
CREATE TABLE `product_attribute_definitions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `product_type_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL COMMENT '属性Key（如：batch_no, model, weld_seam_no）',
  `attribute_name` VARCHAR(100) NOT NULL COMMENT '属性中文名称',
  `data_type` VARCHAR(50) NOT NULL DEFAULT 'string' COMMENT 'string/int/decimal/datetime',
  `is_required` TINYINT(1) NOT NULL DEFAULT 0,
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_product_type` (`product_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='产品属性定义表';

-- ----------------------------
-- 产品实例（具体的一次生产工件）
-- ----------------------------
CREATE TABLE `products` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `product_type_id` BIGINT NOT NULL,
  `product_code` VARCHAR(100) NULL COMMENT '业务唯一编码（可选）',
  `status` VARCHAR(50) NOT NULL DEFAULT 'Running',
  `start_time` DATETIME NULL,
  `end_time` DATETIME NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_product_type` (`product_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='产品实例表';
 
-- ----------------------------
-- 产品的动态属性值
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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='产品属性值表';



-- ----------------------------
-- 为 production_cycle_sessions 增加 product_id
-- ----------------------------
ALTER TABLE `production_cycle_sessions` 
ADD COLUMN `product_id` BIGINT NULL AFTER `device_config_id`,
ADD INDEX `idx_product_id` (`product_id`);

-- ----------------------------
-- 为 event_snapshots 增加 product_id
-- ----------------------------
ALTER TABLE `event_snapshots` 
ADD COLUMN `product_id` BIGINT NULL AFTER `signal_config_id`,
ADD INDEX `idx_product_id` (`product_id`);


-- ----------------------------
-- 扩展 trigger_rules 表
-- ----------------------------
ALTER TABLE `trigger_rules`
ADD COLUMN `product_acquisition_strategy` JSON NULL
COMMENT '产品获取策略配置（JSON）'
AFTER `record_signals`;

ALTER TABLE `trigger_rules`
ADD COLUMN `parameter_mapping` JSON NULL
COMMENT '参数映射配置（从机器人读取哪些寄存器）'
AFTER `product_acquisition_strategy`;





-- ----------------------------
-- 扩展 trigger_rules 表
-- ----------------------------
ALTER TABLE trigger_rules ADD COLUMN alarm_config TEXT;





-- ============================
-- 2026-07-28 闃舵??1锛氱粍缁? + 宸ュ崟 EAV锛堣?﹁?? 20260728_stage1_work_orders.sql锛?
-- ============================

-- ----------------------------
-- 2026-07-28 闂冭埖顔?1閿涙氨绮嶇紒?+ 瀹搞儱宕? EAV
-- 鐠囧嘲婀? MySQL 娑擃厽澧滈崝銊﹀⒔鐞涘本婀伴懘姘?婀伴敍鍫濆讲闁插秴顦查幍褑顢戦崜宥堫嚞绾?顔款吇鐞涖劋绗夌�涙ê婀?閿??
-- ----------------------------

CREATE TABLE IF NOT EXISTS `production_lines` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `code` VARCHAR(50) NOT NULL COMMENT '娴溠呭殠缂傛牜鐖?',
  `name` VARCHAR(100) NOT NULL COMMENT '娴溠呭殠閸氬秶袨',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_code` (`code`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='娴溠呭殠';

CREATE TABLE IF NOT EXISTS `stations` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `production_line_id` BIGINT NOT NULL,
  `code` VARCHAR(50) NOT NULL COMMENT '瀹搞儰缍呯紓鏍?鐖?',
  `name` VARCHAR(100) NOT NULL COMMENT '瀹搞儰缍呴崥宥囆?',
  `device_config_id` BIGINT NULL COMMENT '閸忓疇浠? device_configs.id',
  `description` VARCHAR(500) NULL,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_line_station_code` (`production_line_id`, `code`),
  KEY `idx_station_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儰缍?';

CREATE TABLE IF NOT EXISTS `work_order_types` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL,
  `description` VARCHAR(500) NULL,
  `production_line_id` BIGINT NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wot_line` (`production_line_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儱宕熺猾璇茬�?';

CREATE TABLE IF NOT EXISTS `work_order_attr_defs` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_type_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL,
  `attribute_name` VARCHAR(100) NOT NULL,
  `data_type` VARCHAR(50) NOT NULL DEFAULT 'string',
  `is_required` TINYINT(1) NOT NULL DEFAULT 0,
  `display_order` INT NOT NULL DEFAULT 0,
  `compute_rule_json` TEXT NULL COMMENT '条件公式 JSON：enabled/when/formula',
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_wo_type_attr_key` (`work_order_type_id`, `attribute_key`),
  KEY `idx_wo_attr_type` (`work_order_type_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儱宕熺仦鐐粹偓褍鐣炬稊?;

CREATE TABLE IF NOT EXISTS `work_orders` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_type_id` BIGINT NOT NULL,
  `order_no` VARCHAR(100) NOT NULL COMMENT '娑撴艾濮?/娑撳﹥鐖跺?搞儱宕熼崣?,
  `status` VARCHAR(50) NOT NULL DEFAULT 'Released',
  `planned_qty` DECIMAL(18,4) NOT NULL DEFAULT 1,
  `completed_qty` DECIMAL(18,4) NOT NULL DEFAULT 0,
  `product_type_id` BIGINT NULL COMMENT '瀵板懍楠囨禍褍鎼х猾璇茬�烽敍鍫濅紣閼瑰搫灏?闁板稄绱?',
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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儱宕熺�圭偘绶?';

CREATE TABLE IF NOT EXISTS `work_order_attr_values` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_id` BIGINT NOT NULL,
  `attribute_definition_id` BIGINT NOT NULL,
  `attribute_value` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wo_val_order` (`work_order_id`),
  KEY `idx_wo_val_def` (`attribute_definition_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儱宕熺仦鐐粹偓褍鈧??;

-- ----------------------------
-- 2026-07-28 闂冭埖顔?2閿涙艾浼愰懝娲?鍘ら弬?+ 閸栧綊鍘ら弶鈥叉?? + 閸欏倹鏆熸い?+ 娑撳??褰傜�孤ゎ吀
-- 鐠囧嘲婀? MySQL 娑擃厽澧滈崝銊﹀⒔鐞涘本婀伴懘姘?婀?
-- ----------------------------

CREATE TABLE IF NOT EXISTS `process_recipes` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `name` VARCHAR(100) NOT NULL COMMENT '闁板秵鏌熼崥宥囆?',
  `product_type_id` BIGINT NOT NULL COMMENT '閸栧綊鍘ゆ禍褍鎼х猾璇茬�?',
  `version` INT NOT NULL DEFAULT 1 COMMENT '閻楀牊婀伴崣?,
  `priority` INT NOT NULL DEFAULT 0 COMMENT '娴兼ê鍘涚痪褝绱濈搾濠傘亣鐡掑﹣绱?閸??,
  `enable` TINYINT(1) NOT NULL DEFAULT 1,
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_recipe_product_type` (`product_type_id`),
  KEY `idx_recipe_enable` (`enable`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儴澹撻柊宥嗘煙';

CREATE TABLE IF NOT EXISTS `recipe_match_conditions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `attribute_key` VARCHAR(100) NOT NULL COMMENT '鐎电懓绨? product_attribute_definitions.attribute_key',
  `match_operator` VARCHAR(20) NOT NULL DEFAULT 'eq' COMMENT 'eq/ne/in',
  `attribute_value` VARCHAR(500) NOT NULL COMMENT '閺堢喐婀滈崐纭风幢in 閺冨爼鈧?妤�褰块崚鍡涙??',
  `display_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rmc_recipe` (`recipe_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儴澹撻柊宥嗘煙閸栧綊鍘ら弶鈥叉??';

CREATE TABLE IF NOT EXISTS `recipe_parameters` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `recipe_id` BIGINT NOT NULL,
  `signal_config_id` BIGINT NOT NULL COMMENT '娣団�冲娇闁板秶鐤? ID閿涘牆缍嬮崜宥勮礋 signal_fanucconfigs.id閿??,
  `value_text` VARCHAR(500) NOT NULL COMMENT '閸愭瑥鍙嗛崐鍏兼瀮閺??,
  `sort_order` INT NOT NULL DEFAULT 0,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_rp_recipe` (`recipe_id`),
  KEY `idx_rp_signal` (`signal_config_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儴澹撻柊宥嗘煙閸欏倹鏆熸い?;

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儴澹撴稉瀣?褰傛禒璇插??';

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='瀹搞儴澹撴稉瀣?褰傛禒璇插?熼弰搴ｇ矎';

