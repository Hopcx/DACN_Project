using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T25: nhật ký liêm chính. Xóa lượt thi kéo theo nhật ký (Cascade) để các bước dọn dữ liệu sẵn có không vỡ.
public class AttemptIntegrityEventConfiguration : IEntityTypeConfiguration<AttemptIntegrityEvent>
{
    public void Configure(EntityTypeBuilder<AttemptIntegrityEvent> entity)
    {
        entity.ToTable("AttemptIntegrityEvents");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Kind).HasMaxLength(40).IsRequired();
        entity.Property(x => x.Source).HasMaxLength(10).IsRequired();
        entity.Property(x => x.Ip).HasMaxLength(45);
        entity.Property(x => x.DetailJson).HasMaxLength(500);
        entity.HasIndex(x => new { x.AttemptId, x.RecordedAtUtc });
        entity.HasIndex(x => new { x.AttemptId, x.EventId }).IsUnique().HasFilter("[EventId] IS NOT NULL")
            .HasDatabaseName("UX_AttemptIntegrityEvents_Event");
        entity.HasOne(x => x.Attempt).WithMany().HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Cascade);
    }
}
