-- 中间表（Lookup）：收单不全时，按筛选列唯一命中后，把输出列补进当次 MatchAttributes
-- 执行前请确认库名

CREATE TABLE IF NOT EXISTS lookup_tables (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  name          VARCHAR(100) NOT NULL,
  enable        TINYINT(1)   NOT NULL DEFAULT 1,
  description   VARCHAR(500) NULL,
  created_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (id),
  UNIQUE KEY uk_lookup_tables_name (name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS lookup_table_columns (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  table_id      BIGINT       NOT NULL,
  column_key    VARCHAR(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL COMMENT '键区分大小写，可中文',
  column_name   VARCHAR(100) NULL,
  is_filter     TINYINT(1)   NOT NULL DEFAULT 0 COMMENT '是否作为筛选列',
  is_output     TINYINT(1)   NOT NULL DEFAULT 1 COMMENT '命中后是否写入 MatchAttributes',
  display_order INT          NOT NULL DEFAULT 0,
  PRIMARY KEY (id),
  UNIQUE KEY uk_lookup_col_table_key (table_id, column_key),
  KEY ix_lookup_col_table (table_id),
  CONSTRAINT fk_lookup_col_table FOREIGN KEY (table_id) REFERENCES lookup_tables (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS lookup_table_rows (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  table_id      BIGINT       NOT NULL,
  enable        TINYINT(1)   NOT NULL DEFAULT 1,
  sort_order    INT          NOT NULL DEFAULT 0,
  remark        VARCHAR(200) NULL,
  PRIMARY KEY (id),
  KEY ix_lookup_row_table (table_id),
  CONSTRAINT fk_lookup_row_table FOREIGN KEY (table_id) REFERENCES lookup_tables (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS lookup_table_cells (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  row_id        BIGINT       NOT NULL,
  column_id     BIGINT       NOT NULL,
  value_text    VARCHAR(500) NOT NULL DEFAULT '',
  PRIMARY KEY (id),
  UNIQUE KEY uk_lookup_cell_row_col (row_id, column_id),
  KEY ix_lookup_cell_col (column_id),
  CONSTRAINT fk_lookup_cell_row FOREIGN KEY (row_id) REFERENCES lookup_table_rows (id) ON DELETE CASCADE,
  CONSTRAINT fk_lookup_cell_col FOREIGN KEY (column_id) REFERENCES lookup_table_columns (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
