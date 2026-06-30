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
