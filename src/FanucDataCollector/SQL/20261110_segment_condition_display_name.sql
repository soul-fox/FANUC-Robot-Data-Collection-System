-- 分段工艺库条件列显示名（库级统改落库；列表优先读此字段）
-- 若列已存在会报 Duplicate column，可忽略后继续

ALTER TABLE segment_process_row_conditions
  ADD COLUMN display_name VARCHAR(100) NULL
    COMMENT '条件列显示名（同槽各行一致；空则回退自动名）' AFTER source_key;
