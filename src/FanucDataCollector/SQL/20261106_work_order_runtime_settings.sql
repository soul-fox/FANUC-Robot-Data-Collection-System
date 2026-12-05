-- 工单运行时全局设置（开工并发策略）
-- 执行前请备份。可重复执行。

CREATE TABLE IF NOT EXISTS `work_order_runtime_settings` (
  `id` BIGINT NOT NULL COMMENT '固定为 1',
  `start_concurrency_mode` VARCHAR(50) NOT NULL DEFAULT 'SinglePerLineDevice'
    COMMENT 'Multi=允许多条; SinglePerLineDevice=同产线同设备仅一条 Active',
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='工单运行时全局设置';

INSERT INTO `work_order_runtime_settings` (`id`, `start_concurrency_mode`)
SELECT 1, 'SinglePerLineDevice'
FROM DUAL
WHERE NOT EXISTS (SELECT 1 FROM `work_order_runtime_settings` WHERE `id` = 1);
