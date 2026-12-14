using CSweet.Domain.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSweet.Infrastructure.Persistence;

internal static class PlanningConfigurations
{
    public static void Apply(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PlanningTask>(ConfigurePlanningTask);
        modelBuilder.Entity<PlanningWorkflow>(ConfigurePlanningWorkflow);
    }

    static void ConfigurePlanningTask(EntityTypeBuilder<PlanningTask> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TaskKey).HasMaxLength(128).IsRequired();
        entity.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.AgentKey).HasMaxLength(128);
        entity.Property(x => x.SystemPrompt).HasColumnType("text");
        entity.Property(x => x.UserPrompt).HasColumnType("text");
        entity.Property(x => x.OutputContent).HasColumnType("text");
        entity.Property(x => x.OutputStructuredJson).HasMaxLength(65536);
        entity.Property(x => x.FailureMessage).HasMaxLength(4096);

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(x => new { x.OrganizationId, x.TaskKey });
    }

    static void ConfigurePlanningWorkflow(EntityTypeBuilder<PlanningWorkflow> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Key).HasMaxLength(128).IsRequired();
        entity.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
        entity.Property(x => x.Description).HasColumnType("text");
        entity.Property(x => x.TaskDefinitionJson).HasMaxLength(65536);

        entity.HasIndex(x => x.Key).IsUnique();
    }
}
