using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class WorkOrderRuntimeSettingConfiguration : IEntityTypeConfiguration<WorkOrderRuntimeSetting>
    {
        public void Configure(EntityTypeBuilder<WorkOrderRuntimeSetting> entity)
        {
            entity.ToTable("work_order_runtime_settings");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.StartConcurrencyMode)
                .HasColumnName("start_concurrency_mode")
                .IsRequired()
                .HasMaxLength(50)
                .HasDefaultValue("SinglePerLineDevice");
            entity.Property(e => e.UpdatedAt)
                .HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }
}
