namespace Project.Application.DTOs.ExamDTO
{
    public class ExamCreateDto
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public byte? Status { get; set; }
        public int SubjectId { get; set; }
        public int NumberOfQuestions { get; set; }
        public int NumberOfRepeat { get; set; } = 1;
        public bool? AllowViewResult { get; set; } = true;
        public int? ScoreMethodId { get; set; }
        public double MaximmumMark { get; set; }
        public double PassMark { get; set; }
        /// <summary>T21: 0 = chấm cả câu, 1 = chấm từng phần (câu nhiều mệnh đề, ghép cặp). Không gửi: tạo mới = 0, sửa = giữ nguyên (review N5).</summary>
        public byte? ScoringPolicy { get; set; }
        public int Duration { get; set; }
    }
}
