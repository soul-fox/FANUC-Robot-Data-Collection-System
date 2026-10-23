-- 工艺参数表行条件：支持产品属性 / 信号 / 自定义
-- 若列已存在会报 Duplicate column 错误，可忽略后继续

ALTER TABLE process_sheet_row_conditions
  ADD COLUMN source_type VARCHAR(30) NOT NULL DEFAULT 'ProductAttribute'
    COMMENT 'ProductAttribute|Signal|Custom' AFTER row_id;

ALTER TABLE process_sheet_row_conditions
  ADD COLUMN signal_config_id BIGINT NULL
    COMMENT 'SourceType=Signal 时绑定信号' AFTER attribute_key;
