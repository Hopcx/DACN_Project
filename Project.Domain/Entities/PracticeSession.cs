namespace Project.Domain.Entities;

/// <summary>
/// Phiên luyện tập tự tạo của học viên (To-be 3.2). Tách khỏi ExamAttempts: không gắn lịch thi, không deadline,
/// không vào báo cáo Exam. SnapshotJson là AttemptSnapshot v2 (điểm mỗi câu = 1, có lời giải) — chỉ server đọc.
/// Kind: "practice" (chừa "mock" cho 3.3). RevealMode: "end" | "perQuestion". State: "inProgress" | "finished".
/// </summary>
public class PracticeSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public int SubjectId { get; set; }
    public string Kind { get; set; } = "practice";
    public string RevealMode { get; set; } = "end";
    public string State { get; set; } = "inProgress";
    public string CriteriaJson { get; set; } = "{}";
    public string SnapshotJson { get; set; } = null!;
    public string DraftJson { get; set; } = "[]";
    // To-be T6: Guid câu (trong snapshot) đã "kiểm tra" ở chế độ perQuestion — đã chốt, không đổi lựa chọn được.
    public string CheckedJson { get; set; } = "[]";
    public int Revision { get; set; }
    public int QuestionCount { get; set; }
    public int? CorrectCount { get; set; }
    // To-be T21 (QT21-6): tổng tỉ lệ điểm (chấm từng phần) của phiên đã chốt; CorrectCount = số câu đúng hoàn toàn
    public decimal? Score { get; set; }
    // To-be T23 (Q23-8): điểm CBM (LAPT) của phiên bật "chấm theo độ chắc chắn"; null = không bật
    public decimal? CbmScore { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public DateTime? DeadlineUtc { get; set; }
    // To-be T26 (Q26-7 a): mức gia hạn (%) áp vào thời lượng thi thử lúc tạo phiên
    public int ExtraTimePercent { get; set; }
}
