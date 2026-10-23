-- 点检记录扩展：项标题 / 动作 / 示意图 URL
-- 若列已存在会报错，可忽略对应语句后继续

ALTER TABLE big_screen_inspection_records
  ADD COLUMN item_title VARCHAR(200) NULL AFTER item_id;

ALTER TABLE big_screen_inspection_records
  ADD COLUMN action_name VARCHAR(64) NULL AFTER confirmed;

ALTER TABLE big_screen_inspection_records
  ADD COLUMN image_url VARCHAR(500) NULL AFTER remark;
