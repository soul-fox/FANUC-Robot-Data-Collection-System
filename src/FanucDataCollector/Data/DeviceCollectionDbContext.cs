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
