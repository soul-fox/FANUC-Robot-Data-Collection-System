-- 工艺参数表 / 分段工艺库：筛选条件来源可随信号值切换
-- 例：信号=1 用工单属性 A，信号=2 用工单属性 B
-- 若列已存在会报 Duplicate column，可忽略后继续

ALTER TABLE process_sheet_row_conditions
  ADD COLUMN source_switch_signal_id BIGINT NULL
    COMMENT '产品/工单属性来源随该信号当前值切换' AFTER signal_config_id;

ALTER TABLE process_sheet_row_conditions
  ADD COLUMN source_key_map VARCHAR(2000) NULL
    COMMENT 'JSON [{when,key}] 信号值到属性键' AFTER source_switch_signal_id;

ALTER TABLE segment_process_row_conditions
  ADD COLUMN source_switch_signal_id BIGINT NULL
    COMMENT '产品/工单属性来源随该信号当前值切换' AFTER signal_config_id;

ALTER TABLE segment_process_row_conditions
  ADD COLUMN source_key_map VARCHAR(2000) NULL
    COMMENT 'JSON [{when,key}] 信号值到属性键' AFTER source_switch_signal_id;
