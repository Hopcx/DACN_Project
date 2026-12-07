using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;

namespace Project.Infrastructure.Persistence.Configurations;

// To-be T26: hồ sơ gia hạn thời gian. Chỉ thêm bảng.
public class StudentAccommodationConfiguration : IEntityTypeConfiguration<StudentAccommodation>
{
    public void Configure(EntityTypeBuilder<StudentAccommodation> entity)
    {
        entity.ToTable("StudentAccommodations", t =>
            t.HasCheckConstraint("CK_StudentAccommodations_Percent", "[ExtraTimePercent] IN (0,25,50,100)"));
        entity.HasKey(x => x.UserId);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
