using FanucDataCollector.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Configurations
{
    public class DeviceConfigDtoConfiguration : IEntityTypeConfiguration<DeviceConfigDto>
    {
        public void Configure(EntityTypeBuilder<DeviceConfigDto> entity)
        {
            entity.ToTable("device_configs");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceType).HasColumnName("device_type");
            entity.Property(e => e.DeviceName).HasColumnName("device_name");
            entity.Property(e => e.Enable).HasColumnName("enable");
            entity.Property(e => e.PollingIntervalMs).HasColumnName("polling_interval_ms");
            entity.Property(e => e.Ip).HasColumnName("ip");
            entity.Property(e => e.Port).HasColumnName("port");
            entity.Property(e => e.Rack).HasColumnName("rack");
            entity.Property(e => e.Slot).HasColumnName("slot");
            entity.Property(e => e.HeartbeatEnable).HasColumnName("heartbeat_enable").HasDefaultValue(false);
            entity.Property(e => e.HeartbeatIntervalMs).HasColumnName("heartbeat_interval_ms").HasDefaultValue(1000);
            entity.Property(e => e.HeartbeatSignalConfigId).HasColumnName("heartbeat_signal_config_id");
            entity.Property(e => e.HeartbeatMode).HasColumnName("heartbeat_mode").HasMaxLength(16).HasDefaultValue("toggle");
            entity.Property(e => e.HeartbeatValue).HasColumnName("heartbeat_value").HasMaxLength(64);
            entity.Property(e => e.HeartbeatValueAlt).HasColumnName("heartbeat_value_alt").HasMaxLength(64);
        }
    }
}
