using FanucDataCollector.Options.Siemens;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class SiemensSignalConfigConfiguration : IEntityTypeConfiguration<SiemensSignalConfig>
    {
        public void Configure(EntityTypeBuilder<SiemensSignalConfig> entity)
        {
            entity.ToTable("signal_siemens_configs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceConfigId).HasColumnName("device_config_id");
            entity.Property(e => e.SignalName).HasColumnName("signal_name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.AddressType).HasColumnName("address_type").IsRequired().HasMaxLength(20);
            entity.Property(e => e.DbNumber).HasColumnName("db_number");
            entity.Property(e => e.StartByte).HasColumnName("start_byte");
            entity.Property(e => e.Bit).HasColumnName("bit");
            entity.Property(e => e.DataType).HasColumnName("data_type").IsRequired().HasMaxLength(20);
            entity.Property(e => e.AddressRaw).HasColumnName("address_raw").HasMaxLength(100);
            entity.Property(e => e.Length).HasColumnName("length").HasDefaultValue(1);
            entity.Property(e => e.MinValue).HasColumnName("min_value");
            entity.Property(e => e.MaxValue).HasColumnName("max_value");
            entity.Property(e => e.EnableAlarm).HasColumnName("enable_alarm").HasDefaultValue(true);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.HasIndex(e => e.DeviceConfigId).HasDatabaseName("idx_s7_device");
        }
    }
}
