-- 工单属性适配键：区分大小写 + 正确存中文（utf8mb4_bin）
-- 若已是 bin 可忽略报错；若存在仅大小写不同的重复键，需先手工清理再执行

ALTER TABLE work_order_attr_defs
  MODIFY COLUMN attribute_key VARCHAR(100)
    CHARACTER SET utf8mb4
    COLLATE utf8mb4_bin
    NOT NULL
    COMMENT '适配键（区分大小写，可中文）';
