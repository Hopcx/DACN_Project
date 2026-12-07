using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T5: phiên luyện tập. Chỉ thêm bảng, không đụng ExamAttempts.
public class PracticeSessionConfiguration : IEntityTypeConfiguration<PracticeSession>
{
    public void Configure(EntityTypeBuilder<PracticeSession> entity)
    {
        entity.ToTable("PracticeSessions", t =>
        {
            t.HasCheckConstraint("CK_PracticeSessions_Kind", "[Kind] IN ('practice','mock','review')");
            t.HasCheckConstraint("CK_PracticeSessions_RevealMode", "[RevealMode] IN ('end','perQuestion')");
            t.HasCheckConstraint("CK_PracticeSessions_State", "[State] IN ('inProgress','finished')");
        });
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).ValueGeneratedNever();
        entity.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        entity.Property(x => x.RevealMode).HasMaxLength(20).IsRequired();
        entity.Property(x => x.State).HasMaxLength(20).IsRequired();
        entity.Property(x => x.CriteriaJson).HasColumnType("nvarchar(max)").IsRequired();
        entity.Property(x => x.SnapshotJson).HasColumnType("nvarchar(max)").IsRequired();
        entity.Property(x => x.DraftJson).HasColumnType("nvarchar(max)").IsRequired();
        entity.Property(x => x.CheckedJson).HasColumnType("nvarchar(max)").IsRequired().HasDefaultValue("[]");
        entity.Property(x => x.ExtraTimePercent).HasDefaultValue(0);   // To-be T26
        entity.Property(x => x.Score).HasPrecision(9, 2);   // To-be T21
        entity.Property(x => x.CbmScore).HasPrecision(9, 2);   // To-be T23
        entity.HasIndex(x => new { x.UserId, x.CreatedAtUtc });
        // Worker quét Thi thử quá hạn: index lọc chỉ chứa phiên đang làm có hạn nộp
        entity.HasIndex(x => x.DeadlineUtc).HasDatabaseName("IX_PracticeSessions_OpenDeadline")
            .HasFilter("[State] = 'inProgress' AND [DeadlineUtc] IS NOT NULL");
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Subject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
    }
}
