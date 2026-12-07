using System;

namespace Project.Application.DTOs.ExamScheduleDTO
{
    public class ExamScheduleCreateDto
    {
        public int ExamId { get; set; }
        public string? Title { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string? Description { get; set; }
        public byte? Status { get; set; }
        public int? SubjectId { get; set; }
        public int? RoomId { get; set; }
        // To-be T25 (Q25-1 a): 0 = Thường, 1 = Phòng máy. null khi sửa = giữ nguyên; khi tạo = 0
        public byte? SecurityLevel { get; set; }
    }
}
