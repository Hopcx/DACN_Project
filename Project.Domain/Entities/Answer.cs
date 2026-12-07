using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Project.Domain.Entities
{
    public class Answer
    {
        [Key]
        public int Id { get; set; }

        public int QuestionId { get; set; }

        public string Content { get; set; } = null!;

        public bool IsCorrect { get; set; }

        // To-be T17 (QT17-2): vế phải của câu ghép cặp (loại 5; Content = vế trái). Loại khác NULL.
        public string? MatchContent { get; set; }

        // To-be T27 (Q27-4 a): lời giải của từng phương án (vì sao đúng/sai), ≤ 2000 ký tự; chỉ câu loại 1–3. Giảng viên viết tay
        // hoặc duyệt từ nháp AI (AiArtifacts). Không ảnh hưởng điểm nên sửa được cả khi câu đã dùng (Q27-7 a).
        public string? Explanation { get; set; }

        public byte? Status { get; set; }

        public Guid? CreatedBy { get; set; }

        public Guid? UpdatedBy { get; set; }

        public DateTime? UpdatedAt { get; set; }

        public DateTime? CreatedAt { get; set; }

        public virtual ICollection<AnswerSubmission> AnswerSubmissions { get; set; } = new List<AnswerSubmission>();

        public virtual Question Question { get; set; } = null!;

        public virtual ICollection<QuestionAnswer> QuestionAnswers { get; set; } = new List<QuestionAnswer>();
    }
}
