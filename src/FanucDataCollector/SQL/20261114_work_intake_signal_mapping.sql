-- 工单入口：设备信号通道的「工单字段/属性 ↔ 信号」映射 + 生成信号反写配置
-- 设备信号来源不需要工单导入映射（import_mapping_id）

ALTER TABLE work_intake_profiles
  ADD COLUMN signal_mapping_json LONGTEXT NULL
    COMMENT 'DeviceSignal：{ workOrderTypeId, mappings[{sourceType,sourceKey,signalConfigId}], triggerWriteBackEnable, triggerWriteBackValue }'
    AFTER signal_config_id;
