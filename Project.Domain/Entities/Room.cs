using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Project.Domain.Entities
{
    public class Room
    {
        [Key]
        public int Id { get; set; }

        public string Name { get; set; } = null!;

        public int Capacity { get; set; }

        public string Address { get; set; } = null!;

        public bool? Status { get; set; }

        // To-be T25 (Q25-5 a): dải mạng phòng máy (CIDR, cách nhau dấu phẩy; tối đa 20) — lịch mức "Phòng máy" chỉ nhận IP trong dải
        [MaxLength(1000)]
        public string? AllowedNetworks { get; set; }

        public virtual ICollection<ExamSchedule> ExamSchedules { get; set; } = new List<ExamSchedule>();
    }
}
