-- 操作审计表（谁/何时/从哪/改了啥/前后值）
-- 仅建表，默认不改变业务行为；业务写入审计由后续版本接入
-- 可重复执行

CREATE TABLE IF NOT EXISTS op_log (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  at_utc DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP COMMENT 'UTC 时间',
  user_id BIGINT NULL COMMENT '管理员用户 Id，系统/匿名可空',
  username VARCHAR(64) NULL COMMENT '用户名或 system/rule:xx',
  client_ip VARCHAR(64) NULL,
  user_agent VARCHAR(512) NULL,
  action VARCHAR(64) NOT NULL COMMENT '如 robot.write / config.write / auth.login',
  resource_type VARCHAR(64) NULL COMMENT '如 device / process_sheet / admin_user',
  resource_id VARCHAR(128) NULL,
  http_method VARCHAR(16) NULL,
  path VARCHAR(512) NULL,
  success TINYINT(1) NOT NULL DEFAULT 1,
  before_json MEDIUMTEXT NULL COMMENT '变更前摘要/JSON，过大可截断',
  after_json MEDIUMTEXT NULL COMMENT '变更后摘要/JSON',
  detail VARCHAR(1000) NULL COMMENT '补充说明：规则 Id、信号名等',
  KEY idx_op_log_at (at_utc),
  KEY idx_op_log_user (user_id),
  KEY idx_op_log_action (action),
  KEY idx_op_log_resource (resource_type, resource_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='操作审计';
