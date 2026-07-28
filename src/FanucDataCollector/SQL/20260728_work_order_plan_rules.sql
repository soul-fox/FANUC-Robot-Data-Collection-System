-- 工单计划规则：筛选脏数据 + 多键排序（通用 Template / 工位特定 Specific）
-- 执行前请备份。可重复执行（列/表存在则跳过逻辑由 DBA 自行判断；以下为首次安装脚本）

-- 1) 工单队列字段
ALTER TABLE work_orders
  ADD COLUMN queue_eligible TINYINT(1) NOT NULL DEFAULT 1 COMMENT '是否进入开工队列' AFTER station_id,
  ADD COLUMN queue_filter_reason VARCHAR(500) NULL COMMENT '被筛选原因' AFTER queue_eligible,
  ADD COLUMN sort_order INT NULL COMMENT '队列序号（越小越先）' AFTER queue_filter_reason,
  ADD COLUMN plan_profile_id BIGINT NULL COMMENT '最近应用的计划规则ID' AFTER sort_order;

CREATE INDEX idx_wo_queue ON work_orders (production_line_id, station_id, queue_eligible, sort_order);

-- 2) 计划规则配置（通用/特定）
CREATE TABLE IF NOT EXISTS work_order_plan_profiles (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  name VARCHAR(100) NOT NULL,
  profile_kind VARCHAR(20) NOT NULL DEFAULT 'Template' COMMENT 'Template=通用 Specific=工位特定',
  parent_profile_id BIGINT NULL COMMENT '特定可继承通用（可选）',
  production_line_id BIGINT NULL,
  station_id BIGINT NULL COMMENT 'Specific 必填；Template 为空',
  priority INT NOT NULL DEFAULT 0 COMMENT '同范围匹配时越大优先',
  enable TINYINT(1) NOT NULL DEFAULT 1,
  description VARCHAR(500) NULL,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  CONSTRAINT fk_wopp_parent FOREIGN KEY (parent_profile_id) REFERENCES work_order_plan_profiles(id) ON DELETE SET NULL,
  CONSTRAINT fk_wopp_line FOREIGN KEY (production_line_id) REFERENCES production_lines(id) ON DELETE SET NULL,
  CONSTRAINT fk_wopp_station FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE SET NULL,
  INDEX idx_wopp_scope (profile_kind, production_line_id, station_id, enable, priority)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 3) 筛选条件：全部满足才进入队列；不满足则 queue_eligible=0
CREATE TABLE IF NOT EXISTS work_order_plan_filters (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  profile_id BIGINT NOT NULL,
  field_key VARCHAR(100) NOT NULL COMMENT '内置字段或 attr:属性键，如 plannedStart / attr:color',
  operator VARCHAR(20) NOT NULL DEFAULT 'eq' COMMENT 'eq/ne/in/gt/gte/lt/lte/notEmpty/empty',
  value_text VARCHAR(500) NOT NULL DEFAULT '',
  display_order INT NOT NULL DEFAULT 0,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT fk_wopf_profile FOREIGN KEY (profile_id) REFERENCES work_order_plan_profiles(id) ON DELETE CASCADE,
  INDEX idx_wopf_profile (profile_id, display_order)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 4) 排序键：按 display_order 依次比较
CREATE TABLE IF NOT EXISTS work_order_plan_sort_keys (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  profile_id BIGINT NOT NULL,
  field_key VARCHAR(100) NOT NULL COMMENT '内置字段或 attr:属性键',
  direction VARCHAR(10) NOT NULL DEFAULT 'asc' COMMENT 'asc/desc',
  display_order INT NOT NULL DEFAULT 0,
  created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT fk_wops_profile FOREIGN KEY (profile_id) REFERENCES work_order_plan_profiles(id) ON DELETE CASCADE,
  INDEX idx_wops_profile (profile_id, display_order)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
