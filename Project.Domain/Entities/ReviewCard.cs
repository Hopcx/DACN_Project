namespace Project.Domain.Entities;

/// <summary>
/// To-be T23 (Q22-6/Q23-1 a): thẻ ôn của một học viên với một câu gốc trong ngân hàng — vừa là trạng thái FSRS-6
/// (Stability/Difficulty null = thẻ mới) vừa là "sổ lỗi sai" (InNotebook). Dữ liệu dẫn xuất từ outcome đã chốt;
/// không FK tới câu (câu ẩn/xóa thì thẻ giữ nhưng không hiện).
/// </summary>
public class ReviewCard
{
    public Guid UserId { get; set; }
    public int SourceQuestionId { get; set; }
    public int SubjectId { get; set; }
    // FSRS
    public double? Stability { get; set; }
    public double? Difficulty { get; set; }
    public DateTime DueAtUtc { get; set; }
    public DateTime? LastReviewAtUtc { get; set; }
    public int Reps { get; set; }
    public int Lapses { get; set; }
    // Sổ lỗi sai
    public bool InNotebook { get; set; }
    public string Origin { get; set; } = "wrong";
    public string? ReasonCode { get; set; }
    public string? Note { get; set; }
    public int CorrectStreak { get; set; }
    public DateTime? LastCorrectAtUtc { get; set; }
    public int WrongCount { get; set; }
    public DateTime? LastWrongAtUtc { get; set; }
    public string? LastWrongSourceKind { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    // To-be T24 (Q24-6 a): hiểu sai của phương án đã chọn ở lần sai gần nhất (không FK — hiểu sai ẩn thì không hiện)
    public int? LastMisconceptionId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
