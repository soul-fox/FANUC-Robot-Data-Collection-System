-- ----------------------------
-- 2026-07-28 阶段4：触发规则 actions[]（联动工艺下发 / 开工）
-- ----------------------------

ALTER TABLE `trigger_rules`
  ADD COLUMN `actions` JSON NULL COMMENT '联动动作数组 JSON' AFTER `alarm_config`;
