using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T28 (Q28-8 a): sự kiện gia sư AI. Không FK tới ngữ cảnh (đa hình: phiên luyện tập / lượt thi); FK người dùng, câu, artifact.
public class AiTutorEventConfiguration : IEntityTypeConfiguration<AiTutorEvent>
{
    public void Configure(EntityTypeBuilder<AiTutorEvent> entity)
    {
        entity.ToTable("AiTutorEvents", t =>
        {
            t.HasCheckConstraint("CK_AiTutorEvents_Source", "[Source] IN (N'practice',N'practiceReview',N'examReview',N'notebook')");
            t.HasCheckConstraint("CK_AiTutorEvents_Action",
                "[Action] IN (N'shown',N'opened',N'level2',N'level3',N'helpful',N'notHelpful',N'report')");
        });
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Source).HasMaxLength(20).IsRequired();
        entity.Property(x => x.Action).HasMaxLength(20).IsRequired();
        entity.HasIndex(x => new { x.UserId, x.QuestionId, x.Source, x.Action });
        entity.HasIndex(x => new { x.SubjectId, x.AtUtc });
        entity.HasIndex(x => x.ArtifactId);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Question>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<AiArtifact>().WithMany().HasForeignKey(x => x.ArtifactId).OnDelete(DeleteBehavior.Restrict);
    }
}
