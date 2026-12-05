-- 动作库（Action Flow）：画布图 JSON + 触发规则绑定
-- 执行前请确认库名

CREATE TABLE IF NOT EXISTS action_flows (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  name          VARCHAR(100) NOT NULL,
  enable        TINYINT(1)   NOT NULL DEFAULT 1,
  description   VARCHAR(500) NULL,
  tags          VARCHAR(200) NULL COMMENT '逗号标签，便于检索',
  graph_json    LONGTEXT     NULL COMMENT '画布 nodes+edges JSON',
  created_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (id),
  UNIQUE KEY uk_action_flows_name (name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 触发规则绑定动作流（优先于内嵌 actions JSON）
ALTER TABLE trigger_rules
  ADD COLUMN action_flow_id BIGINT NULL COMMENT '绑定动作流 ID；非空则走动作库执行' AFTER actions;

ALTER TABLE trigger_rules
  ADD KEY ix_trigger_rules_action_flow (action_flow_id);
