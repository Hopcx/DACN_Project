namespace Project.Domain.Entities;

/// <summary>
/// To-be T28 (Q28-8 a): sự kiện dùng gia sư AI — đo tỷ lệ mở sau câu sai. Một dòng cho mỗi (học viên, ngữ cảnh, câu, hành động);
/// "helpful"/"notHelpful"/"report" theo bản tutor (ArtifactId). Không lưu nội dung, không xếp hạng học viên.
/// Source: practice | practiceReview | examReview | notebook. ContextId: phiên luyện tập / lượt thi (null với sổ lỗi sai).
/// Action: shown | opened | level2 | level3 | helpful | notHelpful | report.
/// </summary>
public class AiTutorEvent
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public int QuestionId { get; set; }
    public int SubjectId { get; set; }
    public Guid? ArtifactId { get; set; }
    public string Source { get; set; } = null!;
    public Guid? ContextId { get; set; }
    public string Action { get; set; } = null!;
    public DateTime AtUtc { get; set; }
}
