using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T24: danh mục hiểu sai theo môn + liên kết phương án sai → hiểu sai. Chỉ thêm bảng/cột, không đổi dữ liệu cũ.
public class MisconceptionConfiguration : IEntityTypeConfiguration<Misconception>
{
    public void Configure(EntityTypeBuilder<Misconception> entity)
    {
        entity.ToTable("Misconceptions");
        entity.Property(e => e.Name).HasMaxLength(200).IsRequired();
        entity.Property(e => e.NormalizedName).HasMaxLength(200).IsRequired();
        entity.Property(e => e.Description).HasMaxLength(1000);
        // Tên trùng sau chuẩn hóa trong cùng môn (tính cả hiểu sai đã ẩn, như Tag)
        entity.HasIndex(e => new { e.SubjectId, e.NormalizedName }).IsUnique();
        entity.HasIndex(e => e.ChapterId);
        entity.HasOne<Subject>().WithMany().HasForeignKey(e => e.SubjectId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Chapter>().WithMany().HasForeignKey(e => e.ChapterId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AnswerMisconceptionConfiguration : IEntityTypeConfiguration<AnswerMisconception>
{
    public void Configure(EntityTypeBuilder<AnswerMisconception> entity)
    {
        entity.ToTable("AnswerMisconceptions");
        entity.HasKey(e => e.AnswerId);
        entity.HasIndex(e => e.MisconceptionId);
        // Xóa phương án (sửa câu chưa dùng) → xóa liên kết; hiểu sai đang dùng thì không xóa được (chỉ ẩn)
        entity.HasOne(e => e.Answer).WithMany().HasForeignKey(e => e.AnswerId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(e => e.Misconception).WithMany().HasForeignKey(e => e.MisconceptionId).OnDelete(DeleteBehavior.Restrict);
    }
}
