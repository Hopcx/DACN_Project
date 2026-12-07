namespace Project.Domain.Entities;

/// <summary>
/// To-be T27 (Q27-4 a): nguồn gốc (provenance) của một lần AI soạn nháp. Không có gì đến học viên khi chưa duyệt: duyệt thì nội dung
/// (đã sửa) được ghi vào Answers.Explanation. Lưu model thực trả lời, phiên bản prompt, mã băm đầu vào (cache), số token và chi phí.
/// Status: draft → approved | rejected. Không lưu khóa API hay dữ liệu học viên.
/// </summary>
public class AiArtifact
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = KindOptionExplanation;
    public int QuestionId { get; set; }
    public string Status { get; set; } = StatusDraft;
    public string Model { get; set; } = null!;
    public string PromptVersion { get; set; } = null!;
    public string InputHash { get; set; } = null!;
    /// <summary>JSON [{answerId, explanation}] — nội dung AI trả (bản nháp gốc, không sửa khi duyệt).</summary>
    public string ContentJson { get; set; } = "[]";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CacheReadTokens { get; set; }
    public long CostMicroUsd { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }

    public const string KindOptionExplanation = "optionExplanation";
    public const string StatusDraft = "draft";
    public const string StatusApproved = "approved";
    public const string StatusRejected = "rejected";
}
