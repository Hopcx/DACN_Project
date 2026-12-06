using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T23: thẻ ôn + sổ lỗi sai. Chỉ thêm bảng. Dữ liệu dẫn xuất → xóa theo User (cascade), như QuestionOutcomes.
public class ReviewCardConfiguration : IEntityTypeConfiguration<ReviewCard>
{
    public void Configure(EntityTypeBuilder<ReviewCard> entity)
    {
        entity.ToTable("ReviewCards", t =>
        {
            t.HasCheckConstraint("CK_ReviewCards_Origin", "[Origin] IN ('wrong','manual')");
            t.HasCheckConstraint("CK_ReviewCards_Reason", "[ReasonCode] IS NULL OR [ReasonCode] IN ('notLearned','misconception','misread','calculation','guess')");
        });
        entity.HasKey(x => new { x.UserId, x.SourceQuestionId });
        entity.Property(x => x.Origin).HasMaxLength(10).IsRequired();
        entity.Property(x => x.ReasonCode).HasMaxLength(20);
        entity.Property(x => x.Note).HasMaxLength(200);
        entity.Property(x => x.LastWrongSourceKind).HasMaxLength(20);
        // Ôn tập hôm nay: thẻ đến hạn theo môn; sổ lỗi: thẻ trong sổ theo môn
        entity.HasIndex(x => new { x.UserId, x.SubjectId, x.DueAtUtc });
        entity.HasIndex(x => new { x.UserId, x.SubjectId, x.InNotebook });
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class ReviewCardSourceConfiguration : IEntityTypeConfiguration<ReviewCardSource>
{
    public void Configure(EntityTypeBuilder<ReviewCardSource> entity)
    {
        entity.ToTable("ReviewCardSources", t =>
            t.HasCheckConstraint("CK_ReviewCardSources_SourceKind", "[SourceKind] IN ('exam','practice','mock','review')"));
        entity.HasKey(x => new { x.UserId, x.SourceKind, x.SourceId });
        entity.Property(x => x.SourceKind).HasMaxLength(20).IsRequired();
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
