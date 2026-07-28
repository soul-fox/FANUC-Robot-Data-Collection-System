-- ----------------------------
-- 2026-07-28 通用配方 / 特定配方 + 参数继承
-- 请在已执行 stage2 建表后执行
-- ----------------------------

ALTER TABLE `process_recipes`
  ADD COLUMN `recipe_kind` VARCHAR(20) NOT NULL DEFAULT 'Template' COMMENT 'Template=通用 / Specific=特定' AFTER `product_type_id`;

ALTER TABLE `process_recipes`
  ADD COLUMN `parent_recipe_id` BIGINT NULL COMMENT '特定配方继承的通用配方 ID' AFTER `recipe_kind`;

ALTER TABLE `process_recipes`
  ADD KEY `idx_recipe_kind` (`recipe_kind`);

ALTER TABLE `process_recipes`
  ADD KEY `idx_recipe_parent` (`parent_recipe_id`);

ALTER TABLE `recipe_parameters`
  ADD COLUMN `source_parameter_id` BIGINT NULL COMMENT '覆盖的通用配方参数 ID' AFTER `recipe_id`;

ALTER TABLE `recipe_parameters`
  ADD KEY `idx_rp_source` (`source_parameter_id`);

-- 已有数据视为通用配方
UPDATE `process_recipes` SET `recipe_kind` = 'Template' WHERE `recipe_kind` IS NULL OR `recipe_kind` = '';
