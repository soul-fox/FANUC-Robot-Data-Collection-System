namespace FanucDataCollector.Options
{
    /// <summary>
    /// 可选功能模块开关（阶段 0：写入调试 UI、数据大屏）。
    /// 注意：WriteDebug 仅控制调试页/调试入口暴露；底层 RobotWrite API 仍保留给后续工艺下发等能力。
    /// </summary>
    public class ModulesOptions
    {
        public const string SectionName = "Modules";

        /// <summary>写入调试前端页是否启用（默认 true）。</summary>
        public bool WriteDebug { get; set; } = true;

        /// <summary>数据大屏（管理/编辑/全屏展示）是否启用（默认 true）。</summary>
        public bool BigScreen { get; set; } = true;

        /// <summary>工单模块（组织/类型/工单）是否启用（默认 true；阶段 1 起）。</summary>
        public bool WorkOrder { get; set; } = true;

        /// <summary>工艺配方与下发是否启用（默认 true；阶段 2 起）。</summary>
        public bool Recipe { get; set; } = true;

        /// <summary>
        /// 工艺下发是否强制要求 DeviceScope（默认 false 兼容旧全量；
        /// 产线多设备建议 true，禁止无范围写多台设备）。
        /// </summary>
        public bool RecipeRequireDeviceScope { get; set; } = false;

        /// <summary>上游收单对接是否启用（默认 true；阶段 5 起；依赖 WorkOrder）。</summary>
        public bool Upstream { get; set; } = true;
    }

    /// <summary>对外返回的模块开关快照。</summary>
    public class ModulesStatusDto
    {
        public bool WriteDebug { get; set; }
        public bool BigScreen { get; set; }
        public bool WorkOrder { get; set; }
        public bool Recipe { get; set; }
        public bool RecipeRequireDeviceScope { get; set; }
        public bool Upstream { get; set; }
    }
}
