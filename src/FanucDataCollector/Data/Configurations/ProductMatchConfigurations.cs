using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ProductMatchProfileConfiguration : IEntityTypeConfiguration<ProductMatchProfile>
    {
        public void Configure(EntityTypeBuilder<ProductMatchProfile> entity)
        {
            entity.ToTable("product_match_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.OnMulti).HasColumnName("on_multi").HasMaxLength(20).HasDefaultValue("Latest");
            entity.Property(e => e.OnNotFound).HasColumnName("on_not_found").HasMaxLength(20).HasDefaultValue("AlarmOnly");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasMany(e => e.Rules).WithOne(r => r.Profile).HasForeignKey(r => r.ProfileId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class ProductMatchRuleConfiguration : IEntityTypeConfiguration<ProductMatchRule>
    {
        public void Configure(EntityTypeBuilder<ProductMatchRule> entity)
        {
            entity.ToTable("product_match_rules");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProfileId).HasColumnName("profile_id");
            entity.Property(e => e.SourceField).HasColumnName("source_field").IsRequired().HasMaxLength(100);
            entity.Property(e => e.TargetField).HasColumnName("target_field").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Operator).HasColumnName("operator").HasMaxLength(20).HasDefaultValue("eq");
            entity.Property(e => e.Priority).HasColumnName("priority").HasDefaultValue(0);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }
}
