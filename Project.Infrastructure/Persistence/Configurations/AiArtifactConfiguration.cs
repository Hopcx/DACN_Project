using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T27: nguồn gốc nháp AI. Xóa câu hỏi không có (chỉ ẩn), nên FK Restrict.
public class AiArtifactConfiguration : IEntityTypeConfiguration<AiArtifact>
{
    public void Configure(EntityTypeBuilder<AiArtifact> entity)
    {
        entity.ToTable("AiArtifacts", t =>
        {
            // To-be T28: thêm gia sư AI (tutorHint) với trạng thái flagged / hidden
            t.HasCheckConstraint("CK_AiArtifacts_Status", "[Status] IN (N'draft',N'approved',N'rejected',N'flagged',N'hidden')");
            t.HasCheckConstraint("CK_AiArtifacts_Kind", "[Kind] IN (N'optionExplanation',N'tutorHint',N'questionDraft')");
            // To-be T29: chỉ nháp câu AI được thiếu câu hỏi (lần gọi không tạo được câu nào); nháp câu luôn có môn và lần gọi
            t.HasCheckConstraint("CK_AiArtifacts_Question", "[QuestionId] IS NOT NULL OR [Kind] = N'questionDraft'");
            t.HasCheckConstraint("CK_AiArtifacts_Draft", "[Kind] <> N'questionDraft' OR ([SubjectId] IS NOT NULL AND [BatchId] IS NOT NULL)");
            t.HasCheckConstraint("CK_AiArtifacts_Tokens", "[InputTokens] >= 0 AND [OutputTokens] >= 0 AND [CacheReadTokens] >= 0 AND [CostMicroUsd] >= 0");
        });
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
        entity.Property(x => x.Model).HasMaxLength(100).IsRequired();
        entity.Property(x => x.PromptVersion).HasMaxLength(50).IsRequired();
        entity.Property(x => x.InputHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        entity.Property(x => x.ContentJson).IsRequired();
        entity.Property(x => x.SelectionKey).HasMaxLength(400).IsUnicode(false);   // To-be T28
        entity.HasIndex(x => new { x.QuestionId, x.Kind, x.SelectionKey });   // To-be T28 (Q28-9 a)
        entity.HasIndex(x => new { x.QuestionId, x.InputHash });
        entity.HasIndex(x => new { x.CreatedBy, x.CreatedAtUtc });
        entity.HasIndex(x => x.CreatedAtUtc);
        entity.HasIndex(x => new { x.SubjectId, x.Kind, x.Status });   // To-be T29
        entity.HasOne<Subject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Question>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
