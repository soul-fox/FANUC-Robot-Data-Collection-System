using FanucDataCollector.Options.Fanuc;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Configurations
{
    public class FanucSignalConfigConfiguration : IEntityTypeConfiguration<FanucSignalConfig>
    {
        public void Configure(EntityTypeBuilder<FanucSignalConfig> entity)
        {
            entity.ToTable("signal_fanucconfigs");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceConfigId).HasColumnName("device_config_id");
            entity.Property(e => e.SignalName).HasColumnName("signal_name");
            entity.Property(e => e.AddressType).HasColumnName("address_type");
            entity.Property(e => e.Address).HasColumnName("address");
            entity.Property(e => e.DataType).HasColumnName("data_type");
            entity.Property(e => e.Length).HasColumnName("length");
            entity.Property(e => e.MinValue).HasColumnName("min_value");
            entity.Property(e => e.MaxValue).HasColumnName("max_value");
            entity.Property(e => e.EnableAlarm).HasColumnName("enable_alarm");
        }
    }
}
