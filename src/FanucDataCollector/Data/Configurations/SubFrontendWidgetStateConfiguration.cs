using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class SubFrontendWidgetStateConfiguration : IEntityTypeConfiguration<SubFrontendWidgetState>
    {
        public void Configure(EntityTypeBuilder<SubFrontendWidgetState> builder)
        {
            builder.ToTable("sub_frontend_widget_states");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ConsoleCode).HasColumnName("console_code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.StateJson).HasColumnName("state_json").HasColumnType("longtext").IsRequired();
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            builder.HasIndex(x => new { x.ConsoleCode, x.WidgetId }).IsUnique();
            builder.HasIndex(x => x.ConsoleCode);
        }
    }
}
