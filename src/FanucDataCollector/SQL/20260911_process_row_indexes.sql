-- 大表分页/统计加速（执行一次；若索引已存在会报 Duplicate key name，可忽略）

CREATE INDEX ix_process_sheet_rows_sheet_id ON process_sheet_rows (sheet_id);
CREATE INDEX ix_process_sheet_rows_sheet_sort ON process_sheet_rows (sheet_id, sort_order);
CREATE INDEX ix_process_sheet_columns_sheet_id ON process_sheet_columns (sheet_id);
CREATE INDEX ix_process_sheet_cells_row_id ON process_sheet_cells (row_id);
CREATE INDEX ix_process_sheet_row_conditions_row_id ON process_sheet_row_conditions (row_id);

CREATE INDEX ix_segment_process_rows_library_id ON segment_process_rows (library_id);
CREATE INDEX ix_segment_process_rows_library_sort ON segment_process_rows (library_id, sort_order);
CREATE INDEX ix_segment_process_columns_library_id ON segment_process_columns (library_id);
CREATE INDEX ix_segment_process_cells_row_id ON segment_process_cells (row_id);
CREATE INDEX ix_segment_process_row_conditions_row_id ON segment_process_row_conditions (row_id);
