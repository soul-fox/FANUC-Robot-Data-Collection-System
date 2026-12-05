-- 收单成功后作废同范围未开工工单：入口 / 导入映射各自独立开关（默认关）

ALTER TABLE work_intake_profiles
  ADD COLUMN clear_unstarted_on_receive TINYINT(1) NOT NULL DEFAULT 0
    COMMENT '整批收单成功后作废同范围 Released 未开工工单'
    AFTER download_on_match;

ALTER TABLE work_order_import_profiles
  ADD COLUMN clear_unstarted_on_receive TINYINT(1) NOT NULL DEFAULT 0
    COMMENT '整批收单成功后作废同范围 Released 未开工工单'
    AFTER mappings_json;
