using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T29: ma trận đề — một bài thi một ma trận
public class ExamBlueprintConfiguration : IEntityTypeConfiguration<ExamBlueprint>
{
    public void Configure(EntityTypeBuilder<ExamBlueprint> entity)
    {
        entity.ToTable("ExamBlueprints", t =>
        {
            t.HasCheckConstraint("CK_ExamBlueprints_Params",
                "[ExposureDays] BETWEEN 0 AND 3650 AND [VariantCount] BETWEEN 1 AND 10 AND ([TargetP] IS NULL OR [TargetP] BETWEEN 0 AND 1) " +
                "AND ([MaxOverlapPercent] IS NULL OR [MaxOverlapPercent] BETWEEN 0 AND 100)");
        });
        entity.HasKey(x => x.Id);
        entity.Property(x => x.CellsJson).IsRequired();
        entity.Property(x => x.TargetP).HasPrecision(4, 3);
        entity.HasIndex(x => x.ExamId).IsUnique();
        entity.HasOne<Exam>().WithMany().HasForeignKey(x => x.ExamId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
