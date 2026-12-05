-- 三大表（工艺参数 / 分段工艺 / 中间表）分页与匹配加速索引
-- 幂等：若索引已存在会报 Duplicate key name，可忽略

-- 工艺参数表
CREATE INDEX ix_process_sheets_device_enable_priority ON process_sheets (device_name, enable, priority);
CREATE INDEX ix_process_sheet_row_conditions_row_id ON process_sheet_row_conditions (row_id);

-- 分段工艺库
CREATE INDEX ix_segment_libs_device_enable_priority ON segment_process_libraries (device_name, enable, priority);
CREATE INDEX ix_segment_process_row_conditions_row_id ON segment_process_row_conditions (row_id);

-- 中间表
CREATE INDEX ix_lookup_rows_table_sort ON lookup_table_rows (table_id, sort_order);
CREATE INDEX ix_lookup_rows_table_enable ON lookup_table_rows (table_id, enable);
CREATE INDEX ix_lookup_cells_column_id ON lookup_table_cells (column_id);
