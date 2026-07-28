-- ----------------------------
-- 2026-07-28 阶段2 补丁：参数项支持自定义地址（非信号配置表）
-- 若已执行过 stage2 建表脚本，请再执行本 ALTER
-- ----------------------------

ALTER TABLE `recipe_parameters`
  MODIFY COLUMN `signal_config_id` BIGINT NULL COMMENT '可选：信号配置 ID；空表示自定义地址';

-- 以下列若不存在会报错；已存在可忽略对应语句
ALTER TABLE `recipe_parameters`
  ADD COLUMN `device_name` VARCHAR(100) NULL COMMENT '自定义/冗余设备名' AFTER `signal_config_id`;

ALTER TABLE `recipe_parameters`
  ADD COLUMN `address_type` VARCHAR(50) NULL COMMENT '自定义地址类型' AFTER `device_name`;

ALTER TABLE `recipe_parameters`
  ADD COLUMN `address` INT NULL COMMENT '自定义地址编号' AFTER `address_type`;

ALTER TABLE `recipe_parameters`
  ADD COLUMN `signal_label` VARCHAR(100) NULL COMMENT '可选显示名' AFTER `address`;
