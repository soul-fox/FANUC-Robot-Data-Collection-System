using FanucDataCollector.Data.Configurations;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data
{
    public class DeviceCollectionDbContext : DbContext
    {
        public DeviceCollectionDbContext(DbContextOptions<DeviceCollectionDbContext> options)
        : base(options)
        {
        }

        // 设备主表
        public DbSet<DeviceConfigDto> DeviceConfigs { get; set; }

        // 发那科信号地址表（设备专用）
        public DbSet<FanucSignalConfig> SignalFanucConfigs { get; set; }

        // 后面加西门子时可以继续添加：
        // public DbSet<SiemensSignalConfig> SignalSiemensConfigs { get; set; }

        //新增触发规则表（通用）
        public DbSet<TriggerRuleEntity> TriggerRules { get; set; }

        // 新增：生产循环会话
        public DbSet<ProductionCycleSessionEntity> ProductionCycleSessions { get; set; }

        // 事件快照表
        public DbSet<EventSnapshotEntity> EventSnapshots { get; set; }

        // 新增：产品类型、产品属性定义、产品、产品属性值
        public DbSet<ProductType> ProductTypes { get; set; }

        // 新增：产品属性定义、产品、产品属性值
        public DbSet<ProductAttributeDefinition> ProductAttributeDefinitions { get; set; }

        // 新增：产品、产品属性值
        public DbSet<Product> Products { get; set; }

        // 新增：产品属性值
        public DbSet<ProductAttributeValue> ProductAttributeValues { get; set; }

        // 阶段1：组织 + 工单 EAV
        public DbSet<ProductionLine> ProductionLines { get; set; }
        public DbSet<Station> Stations { get; set; }
        public DbSet<WorkOrderType> WorkOrderTypes { get; set; }
        public DbSet<WorkOrderAttributeDefinition> WorkOrderAttributeDefinitions { get; set; }
        public DbSet<WorkOrder> WorkOrders { get; set; }
        public DbSet<WorkOrderAttributeValue> WorkOrderAttributeValues { get; set; }
        public DbSet<WorkOrderReport> WorkOrderReports { get; set; }
        public DbSet<WorkOrderReceiveLog> WorkOrderReceiveLogs { get; set; }
        public DbSet<WorkOrderPlanProfile> WorkOrderPlanProfiles { get; set; }
        public DbSet<WorkOrderPlanFilter> WorkOrderPlanFilters { get; set; }
        public DbSet<WorkOrderPlanSortKey> WorkOrderPlanSortKeys { get; set; }

        // 阶段2：工艺配方 + 下发审计
        public DbSet<ProcessRecipe> ProcessRecipes { get; set; }
        public DbSet<RecipeMatchCondition> RecipeMatchConditions { get; set; }
        public DbSet<RecipeParameter> RecipeParameters { get; set; }
        public DbSet<RecipeDownloadTask> RecipeDownloadTasks { get; set; }
        public DbSet<RecipeDownloadTaskItem> RecipeDownloadTaskItems { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // 自动应用当前程序集中所有 IEntityTypeConfiguration<T> 的配置
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(DeviceCollectionDbContext).Assembly);

            // 或者手动逐个应用（更明确）：
            // modelBuilder.ApplyConfiguration(new DeviceConfigDtoConfiguration());
            // modelBuilder.ApplyConfiguration(new FanucSignalConfigConfiguration());
        }
    }
}
