using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Project.Domain.Entities
{
    public class ExamSchedule
    {
        [Key]
        public int Id { get; set; }

        public int ExamId { get; set; }

        public string? Title { get; set; }

        public DateTime StartTime { get; set; }

        public DateTime EndTime { get; set; }

        // SQL datetime2 loses DateTimeKind. Existing rows remain unknown until verified.
        public bool IsTimeUtc { get; set; }

        public string? Description { get; set; }

        public byte? Status { get; set; }

        public int? SubjectId { get; set; }

        public int? RoomId { get; set; }

        // To-be T25 (Q25-1 a): 0 = Thường (chỉ ghi nhật ký), 1 = Phòng máy (khóa một thiết bị + dải IP của phòng)
        public byte SecurityLevel { get; set; }

        public Guid? CreatedBy { get; set; }

        public Guid? UpdatedBy { get; set; }

        public DateTime? UpdatedAt { get; set; }

        public DateTime? CreatedAt { get; set; }

        public virtual ICollection<ClassExamSchedule> ClassExamSchedules { get; set; } = new List<ClassExamSchedule>();

        public virtual Exam Exam { get; set; } = null!;

        public virtual Room? Room { get; set; }

        public virtual Subject? Subject { get; set; }

        public virtual ICollection<Submission> Submissions { get; set; } = new List<Submission>();
    }
}
