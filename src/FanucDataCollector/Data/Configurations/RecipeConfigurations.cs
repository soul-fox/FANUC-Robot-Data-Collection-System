using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ProcessRecipeConfiguration : IEntityTypeConfiguration<ProcessRecipe>
    {
        public void Configure(EntityTypeBuilder<ProcessRecipe> entity)
        {
            entity.ToTable("process_recipes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.ProductTypeId).HasColumnName("product_type_id");
            entity.Property(e => e.RecipeKind).HasColumnName("recipe_kind").HasMaxLength(20).HasDefaultValue("Template");
            entity.Property(e => e.ParentRecipeId).HasColumnName("parent_recipe_id");
            entity.Property(e => e.Version).HasColumnName("version").HasDefaultValue(1);
            entity.Property(e => e.Priority).HasColumnName("priority").HasDefaultValue(0);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.ProductTypeId).HasDatabaseName("idx_recipe_product_type");
            entity.HasIndex(e => e.RecipeKind).HasDatabaseName("idx_recipe_kind");
            entity.HasIndex(e => e.ParentRecipeId).HasDatabaseName("idx_recipe_parent");
            entity.HasOne(e => e.ParentRecipe)
                .WithMany(p => p.ChildRecipes)
                .HasForeignKey(e => e.ParentRecipeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(e => e.MatchConditions).WithOne(c => c.Recipe).HasForeignKey(c => c.RecipeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Parameters).WithOne(p => p.Recipe).HasForeignKey(p => p.RecipeId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class RecipeMatchConditionConfiguration : IEntityTypeConfiguration<RecipeMatchCondition>
    {
        public void Configure(EntityTypeBuilder<RecipeMatchCondition> entity)
        {
            entity.ToTable("recipe_match_conditions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.RecipeId).HasColumnName("recipe_id");
            entity.Property(e => e.AttributeKey).HasColumnName("attribute_key").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Operator).HasColumnName("match_operator").HasMaxLength(20).HasDefaultValue("eq");
            entity.Property(e => e.AttributeValue).HasColumnName("attribute_value").IsRequired().HasMaxLength(500);
            entity.Property(e => e.DisplayOrder).HasColumnName("display_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.RecipeId).HasDatabaseName("idx_rmc_recipe");
        }
    }

    public class RecipeParameterConfiguration : IEntityTypeConfiguration<RecipeParameter>
    {
        public void Configure(EntityTypeBuilder<RecipeParameter> entity)
        {
            entity.ToTable("recipe_parameters");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.RecipeId).HasColumnName("recipe_id");
            entity.Property(e => e.SourceParameterId).HasColumnName("source_parameter_id");
            entity.Property(e => e.SignalConfigId).HasColumnName("signal_config_id");
            entity.Property(e => e.DeviceName).HasColumnName("device_name").HasMaxLength(100);
            entity.Property(e => e.AddressType).HasColumnName("address_type").HasMaxLength(50);
            entity.Property(e => e.Address).HasColumnName("address");
            entity.Property(e => e.SignalLabel).HasColumnName("signal_label").HasMaxLength(100);
            entity.Property(e => e.ValueText).HasColumnName("value_text").IsRequired().HasMaxLength(500);
            entity.Property(e => e.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.RecipeId).HasDatabaseName("idx_rp_recipe");
            entity.HasIndex(e => e.SignalConfigId).HasDatabaseName("idx_rp_signal");
            entity.HasIndex(e => e.SourceParameterId).HasDatabaseName("idx_rp_source");
        }
    }

    public class RecipeDownloadTaskConfiguration : IEntityTypeConfiguration<RecipeDownloadTask>
    {
        public void Configure(EntityTypeBuilder<RecipeDownloadTask> entity)
        {
            entity.ToTable("recipe_download_tasks");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.RecipeId).HasColumnName("recipe_id");
            entity.Property(e => e.TriggerSource).HasColumnName("trigger_source").HasMaxLength(50).HasDefaultValue("manual");
            entity.Property(e => e.WorkOrderId).HasColumnName("work_order_id");
            entity.Property(e => e.ProductTypeId).HasColumnName("product_type_id");
            entity.Property(e => e.DeviceScope).HasColumnName("device_scope").HasMaxLength(100);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(50).HasDefaultValue("Pending");
            entity.Property(e => e.FailureStrategy).HasColumnName("failure_strategy").HasMaxLength(50).HasDefaultValue("AlarmOnly");
            entity.Property(e => e.Operator).HasColumnName("operator").HasMaxLength(64);
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(256);
            entity.Property(e => e.Message).HasColumnName("message").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at");
            entity.HasMany(e => e.Items).WithOne(i => i.Task).HasForeignKey(i => i.TaskId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class RecipeDownloadTaskItemConfiguration : IEntityTypeConfiguration<RecipeDownloadTaskItem>
    {
        public void Configure(EntityTypeBuilder<RecipeDownloadTaskItem> entity)
        {
            entity.ToTable("recipe_download_task_items");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TaskId).HasColumnName("task_id");
            entity.Property(e => e.SignalConfigId).HasColumnName("signal_config_id");
            entity.Property(e => e.DeviceName).HasColumnName("device_name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.DeviceType).HasColumnName("device_type").HasMaxLength(50);
            entity.Property(e => e.AddressType).HasColumnName("address_type").IsRequired().HasMaxLength(50);
            entity.Property(e => e.Address).HasColumnName("address");
            entity.Property(e => e.IntendedValue).HasColumnName("intended_value").IsRequired().HasMaxLength(500);
            entity.Property(e => e.Success).HasColumnName("success").HasDefaultValue(false);
            entity.Property(e => e.Message).HasColumnName("message").HasMaxLength(500);
            entity.Property(e => e.ErrorCode).HasColumnName("error_code").HasMaxLength(50);
            entity.Property(e => e.ClientTag).HasColumnName("client_tag").HasMaxLength(128);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.TaskId).HasDatabaseName("idx_rdti_task");
        }
    }
}
