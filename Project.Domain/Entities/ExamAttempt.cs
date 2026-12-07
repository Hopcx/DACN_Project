namespace Project.Domain.Entities;

// New attempts are separate from legacy DoingExam rows whose timezone and linkage are unknown.
public class ExamAttempt
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public int ExamScheduleId { get; set; }
    public int ExamId { get; set; }
    public int ExamDetailId { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string State { get; set; } = "inProgress";
    public int Revision { get; set; }
    public string SnapshotJson { get; set; } = null!;
    public string DraftJson { get; set; } = "[]";
    public double PassMark { get; set; }
    public bool AllowViewResult { get; set; }
    // To-be T25: khóa phiên (SHA-256 hex của khóa cấp cho thiết bị; null = lần mở kế tiếp được nhận khóa mới),
    // IP lần cuối server thấy, cờ "cần xem" tính lại mỗi lần ghi nhật ký, số sự kiện phía trình duyệt đã ghi/bị bỏ (vượt trần)
    public string? SessionKeyHash { get; set; }
    public string? LastIp { get; set; }
    public string? IntegrityFlags { get; set; }
    public int ClientEventCount { get; set; }
    public int ClientEventOverflow { get; set; }
    // To-be T26: mức gia hạn (%) chụp lúc mở bài (Q26-4 a) và tổng phút giáo viên cộng thêm khi có sự cố (Q26-5 a, ≤ 120)
    public int ExtraTimePercent { get; set; }
    public int ExtraMinutesGranted { get; set; }
    public ExamAttemptSubmission? Submission { get; set; }
}

public class ExamAttemptSubmission
{
    public Guid ExamAttemptId { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public long? TimeTakenSeconds { get; set; }
    public decimal TotalMark { get; set; }
    public bool IsPassed { get; set; }
    public string AnswersJson { get; set; } = null!;
    public DateTime? VoidedAtUtc { get; set; }
    public Guid? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }
    public ExamAttempt Attempt { get; set; } = null!;
}
