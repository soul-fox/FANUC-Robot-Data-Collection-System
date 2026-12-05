-- 工单类型属性：条件公式计算规则
-- 例：当 C=2 时 B=(G-D)/2 → compute_rule_json = {"enabled":true,"when":{"key":"C","op":"eq","value":"2"},"formula":"(G-D)/2"}

ALTER TABLE work_order_attr_defs
  ADD COLUMN compute_rule_json TEXT NULL
    COMMENT '条件公式 JSON：enabled/when/formula'
  AFTER display_order;
