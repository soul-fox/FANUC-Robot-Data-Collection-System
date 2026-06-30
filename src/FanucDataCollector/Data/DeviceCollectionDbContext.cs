using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using Microsoft.EntityFrameworkCore;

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

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // 自动应用当前程序集中所有 IEntityTypeConfiguration<T> 的配置
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(DeviceCollectionDbContext).Assembly);

            // 或者手动逐个应用（更明确）：
            // modelBuilder.ApplyConfiguration(new DeviceConfigDtoConfiguration());
            // modelBuilder.ApplyConfiguration(new FanucSignalConfigConfiguration());
        }

        //protected override void OnModelCreating(ModelBuilder modelBuilder)
        //{
        //    base.OnModelCreating(modelBuilder);

        //    // ==================== DeviceConfigDto 映射 ====================
        //    modelBuilder.Entity<DeviceConfigDto>(entity =>
        //    {
        //        entity.ToTable("device_configs");

        //        // 明确指定属性和数据库列的对应关系
        //        entity.Property(e => e.Id).HasColumnName("id");
        //        entity.Property(e => e.DeviceType).HasColumnName("device_type");
        //        entity.Property(e => e.DeviceName).HasColumnName("device_name");   // 关键！
        //        entity.Property(e => e.Enable).HasColumnName("enable");
        //        entity.Property(e => e.PollingIntervalMs).HasColumnName("polling_interval_ms");
        //        entity.Property(e => e.Ip).HasColumnName("ip");
        //        entity.Property(e => e.Port).HasColumnName("port");
        //    });

        //    // ==================== FanucSignalConfig 映射 ====================
        //    modelBuilder.Entity<FanucSignalConfig>(entity =>
        //    {
        //        entity.ToTable("signal_fanucconfigs");

        //        entity.Property(e => e.Id).HasColumnName("id");
        //        entity.Property(e => e.DeviceConfigId).HasColumnName("device_config_id");
        //        entity.Property(e => e.SignalName).HasColumnName("signal_name");
        //        entity.Property(e => e.AddressType).HasColumnName("address_type");
        //        entity.Property(e => e.Address).HasColumnName("address");
        //        entity.Property(e => e.DataType).HasColumnName("data_type");
        //        entity.Property(e => e.Length).HasColumnName("length");
        //        entity.Property(e => e.MinValue).HasColumnName("min_value");
        //        entity.Property(e => e.MaxValue).HasColumnName("max_value");
        //        entity.Property(e => e.EnableAlarm).HasColumnName("enable_alarm");
        //    });
        //}
    }
}
