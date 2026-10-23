-- 工单入口：追溯模式 Product | WorkOrder
-- 若列已存在会报 Duplicate column，可忽略

ALTER TABLE work_intake_profiles
  ADD COLUMN trace_mode VARCHAR(20) NOT NULL DEFAULT 'Product'
    COMMENT 'Product=产品追溯可建产品; WorkOrder=工单追溯禁止建产品'
    AFTER download_on_match;
