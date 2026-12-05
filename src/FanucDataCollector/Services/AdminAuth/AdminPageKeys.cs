namespace FanucDataCollector.Services.AdminAuth
{
    /// <summary>总后台菜单权限键：一级 + 配置管理二级（config.xxx）。</summary>
    public static class AdminPageKeys
    {
        public const string Monitor = "monitor";
        public const string BigScreen = "big-screen";
        public const string Traceability = "traceability";
        public const string Alarm = "alarm";
        public const string Product = "product";
        public const string WorkOrder = "work-order";
        public const string Write = "write";
        public const string Config = "config";
        public const string Health = "health";
        /// <summary>用户管理：仅超管。</summary>
        public const string Users = "users";

        public static readonly string[] TopLevelAssignable =
        {
            Monitor, BigScreen, Traceability, Alarm, Product, WorkOrder, Write, Config, Health
        };

        /// <summary>配置管理二级菜单：key = config.{tab}</summary>
        public static readonly (string Key, string Tab, string Label)[] ConfigTabs =
        {
            ("config.devices", "devices", "设备配置"),
            ("config.signals", "signals", "信号配置"),
            ("config.action-flows", "action-flows", "动作库"),
            ("config.trigger-rules", "trigger-rules", "触发规则"),
            ("config.alarm-thresholds", "alarm-thresholds", "报警阈值"),
            ("config.product-types", "product-types", "产品类型"),
            ("config.work-order-types", "work-order-types", "工单类型"),
            ("config.work-order-org", "work-order-org", "工单组织"),
            ("config.work-order-plan", "work-order-plan", "工单计划规则"),
            ("config.work-order-import", "work-order-import", "工单导入映射"),
            ("config.product-match", "product-match", "产品匹配"),
            ("config.work-intake", "work-intake", "工单入口"),
            ("config.process-sheets", "process-sheets", "工艺参数表"),
            ("config.segment-process", "segment-process", "分段工艺库"),
            ("config.lookup-tables", "lookup-tables", "中间表补全"),
            ("config.weld-data-import", "weld-data-import", "焊接数据导入"),
            ("config.sub-frontends", "sub-frontends", "子前端")
        };

        public static readonly string[] AllConfigTabKeys =
            ConfigTabs.Select(t => t.Key).ToArray();

        /// <summary>可分配给使用用户的全部键（一级 + 配置二级）。</summary>
        public static readonly string[] AllAssignable =
            TopLevelAssignable.Concat(AllConfigTabKeys).ToArray();

        public static string ConfigTabKey(string tab) => $"config.{tab}";

        public static bool IsKnown(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            var k = key.Trim();
            return TopLevelAssignable.Contains(k, StringComparer.OrdinalIgnoreCase)
                   || AllConfigTabKeys.Contains(k, StringComparer.OrdinalIgnoreCase);
        }
    }
}
