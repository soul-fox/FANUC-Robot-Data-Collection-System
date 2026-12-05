using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ProductionLineConfiguration : IEntityTypeConfiguration<ProductionLine>
    {
        public void Configure(EntityTypeBuilder<ProductionLine> entity)
        {
            entity.ToTable("production_lines");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Code).HasColumnName("code").IsRequired().HasMaxLength(50);
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.Code).IsUnique().HasDatabaseName("uk_line_code");
        }
    }

    public class StationConfiguration : IEntityTypeConfiguration<Station>
    {
        public void Configure(EntityTypeBuilder<Station> entity)
        {
            entity.ToTable("stations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProductionLineId).HasColumnName("production_line_id");
            entity.Property(e => e.Code).HasColumnName("code").IsRequired().HasMaxLength(50);
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.DeviceConfigId).HasColumnName("device_config_id");
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => new { e.ProductionLineId, e.Code }).IsUnique().HasDatabaseName("uk_line_station_code");
            entity.HasOne(e => e.ProductionLine)
                .WithMany(l => l.Stations)
                .HasForeignKey(e => e.ProductionLineId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class WorkOrderTypeConfiguration : IEntityTypeConfiguration<WorkOrderType>
    {
        public void Configure(EntityTypeBuilder<WorkOrderType> entity)
        {
            entity.ToTable("work_order_types");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.ProductionLineId).HasColumnName("production_line_id");
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasMany(e => e.AttributeDefinitions)
                .WithOne(d => d.WorkOrderType)
                .HasForeignKey(d => d.WorkOrderTypeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.WorkOrders)
                .WithOne(w => w.WorkOrderType)
                .HasForeignKey(w => w.WorkOrderTypeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ProductionLine)
                .WithMany(l => l.WorkOrderTypes)
                .HasForeignKey(e => e.ProductionLineId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class WorkOrderAttributeDefinitionConfiguration : IEntityTypeConfiguration<WorkOrderAttributeDefinition>
    {
        public void Configure(EntityTypeBuilder<WorkOrderAttributeDefinition> entity)
        {
            entity.ToTable("work_order_attr_defs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.WorkOrderTypeId).HasColumnName("work_order_type_id");
            entity.Property(e => e.AttributeKey).HasColumnName("attribute_key").IsRequired().HasMaxLength(100)
                .UseCollation("utf8mb4_bin");
            entity.Property(e => e.AttributeName).HasColumnName("attribute_name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.DataType).HasColumnName("data_type").HasMaxLength(50).HasDefaultValue("string");
            entity.Property(e => e.IsRequired).HasColumnName("is_required").HasDefaultValue(false);
            entity.Property(e => e.DisplayOrder).HasColumnName("display_order").HasDefaultValue(0);
            entity.Property(e => e.ComputeRuleJson).HasColumnName("compute_rule_json");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.WorkOrderTypeId).HasDatabaseName("idx_wo_attr_type");
            entity.HasIndex(e => new { e.WorkOrderTypeId, e.AttributeKey }).IsUnique().HasDatabaseName("uk_wo_type_attr_key");
        }
    }

    public class WorkOrderConfiguration : IEntityTypeConfiguration<WorkOrder>
    {
        public void Configure(EntityTypeBuilder<WorkOrder> entity)
        {
            entity.ToTable("work_orders");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.WorkOrderTypeId).HasColumnName("work_order_type_id");
            entity.Property(e => e.OrderNo).HasColumnName("order_no").IsRequired().HasMaxLength(100);
            entity.Property(e => e.SourceSystem).HasColumnName("source_system").HasMaxLength(50);
            entity.Property(e => e.ExternalId).HasColumnName("external_id").HasMaxLength(100);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(50).HasDefaultValue("Released");
            entity.Property(e => e.PlannedQty).HasColumnName("planned_qty").HasPrecision(18, 4).HasDefaultValue(1m);
            entity.Property(e => e.CompletedQty).HasColumnName("completed_qty").HasPrecision(18, 4).HasDefaultValue(0m);
            entity.Property(e => e.ProductTypeId).HasColumnName("product_type_id");
            entity.Property(e => e.ProductAttributesJson).HasColumnName("product_attributes_json");
            entity.Property(e => e.ProductionLineId).HasColumnName("production_line_id");
            entity.Property(e => e.StationId).HasColumnName("station_id");
            entity.Property(e => e.QueueEligible).HasColumnName("queue_eligible").HasDefaultValue(true);
            entity.Property(e => e.QueueFilterReason).HasColumnName("queue_filter_reason").HasMaxLength(500);
            entity.Property(e => e.SortOrder).HasColumnName("sort_order");
            entity.Property(e => e.PlanProfileId).HasColumnName("plan_profile_id");
            entity.Property(e => e.PlannedStart).HasColumnName("planned_start");
            entity.Property(e => e.PlannedEnd).HasColumnName("planned_end");
            entity.Property(e => e.ActualStartAt).HasColumnName("actual_start_at");
            entity.Property(e => e.ActualEndAt).HasColumnName("actual_end_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.OrderNo).IsUnique().HasDatabaseName("uk_wo_order_no");
            entity.HasIndex(e => e.WorkOrderTypeId).HasDatabaseName("idx_wo_type");
            entity.HasIndex(e => e.Status).HasDatabaseName("idx_wo_status");
            entity.HasIndex(e => new { e.SourceSystem, e.ExternalId }).HasDatabaseName("idx_wo_source_ext");
            entity.HasIndex(e => new { e.ProductionLineId, e.StationId, e.QueueEligible, e.SortOrder })
                .HasDatabaseName("idx_wo_queue");
            entity.HasOne(e => e.ProductionLine)
                .WithMany(l => l.WorkOrders)
                .HasForeignKey(e => e.ProductionLineId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Station)
                .WithMany(s => s.WorkOrders)
                .HasForeignKey(e => e.StationId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(e => e.Reports)
                .WithOne(r => r.WorkOrder)
                .HasForeignKey(r => r.WorkOrderId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class WorkOrderReceiveLogConfiguration : IEntityTypeConfiguration<WorkOrderReceiveLog>
    {
        public void Configure(EntityTypeBuilder<WorkOrderReceiveLog> entity)
        {
            entity.ToTable("work_order_receive_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BatchId).HasColumnName("batch_id").HasMaxLength(64);
            entity.Property(e => e.SourceSystem).HasColumnName("source_system").IsRequired().HasMaxLength(50);
            entity.Property(e => e.ExternalId).HasColumnName("external_id").HasMaxLength(100);
            entity.Property(e => e.OrderNo).HasColumnName("order_no").IsRequired().HasMaxLength(100);
            entity.Property(e => e.WorkOrderId).HasColumnName("work_order_id");
            entity.Property(e => e.Action).HasColumnName("action").IsRequired().HasMaxLength(30);
            entity.Property(e => e.AutoDownloadRecipe).HasColumnName("auto_download_recipe");
            entity.Property(e => e.AutoStart).HasColumnName("auto_start");
            entity.Property(e => e.RecipeTaskId).HasColumnName("recipe_task_id");
            entity.Property(e => e.Success).HasColumnName("success");
            entity.Property(e => e.Message).HasColumnName("message").HasMaxLength(500);
            entity.Property(e => e.RequestJson).HasColumnName("request_json");
            entity.Property(e => e.Operator).HasColumnName("operator").HasMaxLength(64);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.OrderNo).HasDatabaseName("idx_recv_order_no");
            entity.HasIndex(e => e.BatchId).HasDatabaseName("idx_recv_batch");
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("idx_recv_created");
        }
    }

    public class WorkOrderReportConfiguration : IEntityTypeConfiguration<WorkOrderReport>
    {
        public void Configure(EntityTypeBuilder<WorkOrderReport> entity)
        {
            entity.ToTable("work_order_reports");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.WorkOrderId).HasColumnName("work_order_id");
            entity.Property(e => e.ReportQty).HasColumnName("report_qty").HasPrecision(18, 4);
            entity.Property(e => e.CompletedQtyAfter).HasColumnName("completed_qty_after").HasPrecision(18, 4);
            entity.Property(e => e.IsComplete).HasColumnName("is_complete").HasDefaultValue(false);
            entity.Property(e => e.Operator).HasColumnName("operator").HasMaxLength(64);
            entity.Property(e => e.Remark).HasColumnName("remark").HasMaxLength(256);
            entity.Property(e => e.RecipeDownloadTaskId).HasColumnName("recipe_download_task_id");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.WorkOrderId).HasDatabaseName("idx_wor_order");
        }
    }

    public class WorkOrderAttributeValueConfiguration : IEntityTypeConfiguration<WorkOrderAttributeValue>
    {
        public void Configure(EntityTypeBuilder<WorkOrderAttributeValue> entity)
        {
            entity.ToTable("work_order_attr_values");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.WorkOrderId).HasColumnName("work_order_id");
            entity.Property(e => e.AttributeDefinitionId).HasColumnName("attribute_definition_id");
            entity.Property(e => e.AttributeValue).HasColumnName("attribute_value").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.WorkOrderId).HasDatabaseName("idx_wo_val_order");
            entity.HasIndex(e => e.AttributeDefinitionId).HasDatabaseName("idx_wo_val_def");
            entity.HasOne(e => e.WorkOrder)
                .WithMany(w => w.AttributeValues)
                .HasForeignKey(e => e.WorkOrderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AttributeDefinition)
                .WithMany(d => d.AttributeValues)
                .HasForeignKey(e => e.AttributeDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}
