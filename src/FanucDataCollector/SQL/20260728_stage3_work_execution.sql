-- ----------------------------
-- 2026-07-28 阶段3：开工报工 + 报工审计
-- ----------------------------

ALTER TABLE `work_orders`
  ADD COLUMN `actual_start_at` DATETIME NULL COMMENT '实际开工时间' AFTER `planned_end`;

ALTER TABLE `work_orders`
  ADD COLUMN `actual_end_at` DATETIME NULL COMMENT '实际完工时间' AFTER `actual_start_at`;

CREATE TABLE IF NOT EXISTS `work_order_reports` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `work_order_id` BIGINT NOT NULL,
  `report_qty` DECIMAL(18,4) NOT NULL DEFAULT 0 COMMENT '本次报工数量',
  `completed_qty_after` DECIMAL(18,4) NOT NULL DEFAULT 0 COMMENT '报工后累计完成数',
  `is_complete` TINYINT(1) NOT NULL DEFAULT 0 COMMENT '是否标记完工',
  `operator` VARCHAR(64) NULL,
  `remark` VARCHAR(256) NULL,
  `recipe_download_task_id` BIGINT NULL COMMENT '关联工艺下发任务（开工时）',
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_wor_order` (`work_order_id`),
  KEY `idx_wor_created` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单报工审计';
