using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Configurations
{
    public class ProductAttributeDefinitionConfiguration : IEntityTypeConfiguration<ProductAttributeDefinition>
    {
        public void Configure(EntityTypeBuilder<ProductAttributeDefinition> entity)
        {
            entity.ToTable("product_attribute_definitions");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProductTypeId).HasColumnName("product_type_id");
            entity.Property(e => e.AttributeKey).HasColumnName("attribute_key").IsRequired().HasMaxLength(100);
            entity.Property(e => e.AttributeName).HasColumnName("attribute_name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.DataType).HasColumnName("data_type").HasMaxLength(50).HasDefaultValue("string");
            entity.Property(e => e.IsRequired).HasColumnName("is_required").HasDefaultValue(false);
            entity.Property(e => e.DisplayOrder).HasColumnName("display_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasIndex(e => e.ProductTypeId).HasDatabaseName("idx_product_type");

            entity.HasOne(e => e.ProductType)
                .WithMany(p => p.AttributeDefinitions)
                .HasForeignKey(e => e.ProductTypeId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
