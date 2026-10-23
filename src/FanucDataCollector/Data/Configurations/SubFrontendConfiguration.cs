using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class SubFrontendConfiguration : IEntityTypeConfiguration<SubFrontend>
    {
        public void Configure(EntityTypeBuilder<SubFrontend> builder)
        {
            builder.ToTable("sub_frontends");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            builder.Property(x => x.Enable).HasColumnName("enable");
            builder.Property(x => x.NavMode).HasColumnName("nav_mode").HasMaxLength(20).IsRequired();
            builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            builder.Property(x => x.LayoutJson).HasColumnName("layout_json").HasColumnType("longtext").IsRequired();
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            builder.HasIndex(x => x.Code).IsUnique();
            builder.HasIndex(x => x.Enable);
        }
    }
}
