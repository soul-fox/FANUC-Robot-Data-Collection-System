-- ----------------------------
-- 2026-07-28 阶段5：上游收单（来源字段 + 收单审计）
-- ----------------------------

ALTER TABLE `work_orders`
  ADD COLUMN `source_system` VARCHAR(50) NULL COMMENT '来源系统：Manual/MES/ERP/Import/...' AFTER `order_no`,
  ADD COLUMN `external_id` VARCHAR(100) NULL COMMENT '上游外部主键' AFTER `source_system`;

-- 若存在重复 order_no 请先清理；再升级为唯一索引
ALTER TABLE `work_orders` DROP INDEX `idx_wo_order_no`;
ALTER TABLE `work_orders` ADD UNIQUE INDEX `uk_wo_order_no` (`order_no`);
ALTER TABLE `work_orders` ADD INDEX `idx_wo_source_ext` (`source_system`, `external_id`);

CREATE TABLE IF NOT EXISTS `work_order_receive_logs` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `batch_id` VARCHAR(64) NULL COMMENT '批量收单批次号',
  `source_system` VARCHAR(50) NOT NULL DEFAULT 'Upstream',
  `external_id` VARCHAR(100) NULL,
  `order_no` VARCHAR(100) NOT NULL,
  `work_order_id` BIGINT NULL,
  `action` VARCHAR(30) NOT NULL COMMENT 'Created/Updated/Skipped/Failed',
  `auto_download_recipe` TINYINT(1) NOT NULL DEFAULT 0,
  `auto_start` TINYINT(1) NOT NULL DEFAULT 0,
  `recipe_task_id` BIGINT NULL,
  `success` TINYINT(1) NOT NULL DEFAULT 1,
  `message` VARCHAR(500) NULL,
  `request_json` JSON NULL,
  `operator` VARCHAR(64) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  INDEX `idx_recv_order_no` (`order_no`),
  INDEX `idx_recv_batch` (`batch_id`),
  INDEX `idx_recv_created` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='上游工单收单审计';
