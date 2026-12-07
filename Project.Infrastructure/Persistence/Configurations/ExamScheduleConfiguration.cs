using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Project.Domain.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Project.Infrastructure.Persistence.Configurations
{
    // ExamScheduleConfiguration
    public class ExamScheduleConfiguration : IEntityTypeConfiguration<ExamSchedule>
    {
        public void Configure(EntityTypeBuilder<ExamSchedule> entity)
        {
            entity.Property(e => e.IsTimeUtc).HasDefaultValue(false);
            entity.Property(e => e.SecurityLevel).HasDefaultValue((byte)0);   // To-be T25
            entity.HasIndex(e => e.ExamId);
            entity.HasIndex(e => e.RoomId);
            entity.HasIndex(e => e.SubjectId);

            entity.HasOne(d => d.Exam)
                  .WithMany(p => p.ExamSchedules)
                  .HasForeignKey(d => d.ExamId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(d => d.Room)
                  .WithMany(p => p.ExamSchedules)
                  .HasForeignKey(d => d.RoomId);

            entity.HasOne(d => d.Subject)
                  .WithMany(p => p.ExamSchedules)
                  .HasForeignKey(d => d.SubjectId);
        }
    }

}
