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
    /// <summary>To-be T29: null chỉ với nháp câu AI không tạo được câu nào (lỗi đã tính tiền / toàn câu trùng) — vẫn ghi chi phí.</summary>
    public int? QuestionId { get; set; }
    /// <summary>To-be T29: môn của lần sinh nháp câu (questionDraft); null với loại khác.</summary>
    public int? SubjectId { get; set; }
    /// <summary>To-be T29: một lần gọi AI sinh nhiều câu → các dòng cùng BatchId (hạn mức ngày đếm theo lần gọi).</summary>
    public Guid? BatchId { get; set; }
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

    /// <summary>
    /// To-be T28 (Q28-9 a): gia sư AI — Id các phương án (Answers.Id) học viên đã chọn, tăng dần, nối bằng dấu phẩy; "" = không có
    /// lựa chọn (sổ lỗi sai không còn biết lần chọn). Null với lời giải phương án (T27).
    /// </summary>
    public string? SelectionKey { get; set; }
    /// <summary>To-be T28: bản giảng viên sửa khi duyệt (cùng dạng ContentJson). Học viên thấy bản này nếu có; ContentJson giữ bản AI gốc.</summary>
    public string? ApprovedContentJson { get; set; }

    public const string KindOptionExplanation = "optionExplanation";
    public const string KindTutorHint = "tutorHint";   // To-be T28
    public const string KindQuestionDraft = "questionDraft";   // To-be T29: câu do AI soạn (draft → approved | rejected)
    public const string StatusDraft = "draft";
    public const string StatusApproved = "approved";
    public const string StatusRejected = "rejected";
    // To-be T28 (Q28-5 a): gia sư AI — draft = chưa kiểm duyệt (vẫn hiện, có nhãn); flagged = học viên báo sai (ẩn chờ giảng viên);
    // hidden = giảng viên ẩn hẳn. Hai trạng thái này không bao giờ đến học viên và chặn sinh lại cùng đầu vào.
    public const string StatusFlagged = "flagged";
    public const string StatusHidden = "hidden";
}
