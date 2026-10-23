-- 主会话挂工单追溯（S4）
-- 若列已存在会报 Duplicate column，可忽略

ALTER TABLE production_cycle_sessions
  ADD COLUMN work_order_id BIGINT NULL
    COMMENT '工单追溯模式挂载的工单ID'
    AFTER product_id;

CREATE INDEX idx_pcs_work_order_id ON production_cycle_sessions (work_order_id);
