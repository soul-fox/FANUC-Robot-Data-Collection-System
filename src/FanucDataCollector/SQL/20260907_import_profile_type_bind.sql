-- 导入映射：绑定工单类型 + 属性来源；工单可挂产品侧属性 JSON
-- 若列已存在可忽略报错

ALTER TABLE work_order_import_profiles
  ADD COLUMN work_order_type_id BIGINT NULL
    COMMENT '本方案绑定的工单类型（一条方案一类）'
    AFTER description;

ALTER TABLE work_order_import_profiles
  ADD COLUMN product_type_id BIGINT NULL
    COMMENT '属性来源含产品时绑定的产品类型'
    AFTER work_order_type_id;

ALTER TABLE work_order_import_profiles
  ADD COLUMN attribute_source VARCHAR(20) NOT NULL DEFAULT 'WorkOrder'
    COMMENT 'WorkOrder | Product | Mixed'
    AFTER product_type_id;

ALTER TABLE work_orders
  ADD COLUMN product_attributes_json TEXT NULL
    COMMENT '导入/收单带来的产品侧属性 JSON（键区分大小写）'
    AFTER product_type_id;
