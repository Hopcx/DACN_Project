namespace Project.Domain.Entities;

/// <summary>
/// To-be T25 (Q25-2/3 a): một dòng của nhật ký liêm chính một lượt thi.
/// Source "client" = trình duyệt gửi (có ClientAtUtc, chống trùng theo EventId); "server" = server tự ghi (không giả mạo được).
/// DetailJson nhỏ (≤ 500 ký tự): độ dài copy/paste, thời gian rời tab, lý do, ... — không bao giờ chứa nội dung bài làm.
/// </summary>
public class AttemptIntegrityEvent
{
    public long Id { get; set; }
    public Guid AttemptId { get; set; }
    public string Kind { get; set; } = null!;
    public string Source { get; set; } = null!;
    public DateTime? ClientAtUtc { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string? Ip { get; set; }
    public string? DetailJson { get; set; }
    public Guid? EventId { get; set; }
    public Guid? ActorUserId { get; set; }
    public ExamAttempt Attempt { get; set; } = null!;
}
