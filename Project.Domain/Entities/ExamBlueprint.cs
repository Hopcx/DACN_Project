namespace Project.Domain.Entities;

/// <summary>
/// To-be T29 (Q29-2/3 a): ma trận đề của một bài thi — các ô chương × mức độ (CellsJson: [{chapterId|null, questionLevelId, count}],
/// chapterId null = "chương bất kỳ") và tham số bộ chọn câu. Mỗi bài thi tối đa một ma trận; sửa được khi bài thi chưa công khai.
/// </summary>
public class ExamBlueprint
{
    public int Id { get; set; }
    public int ExamId { get; set; }
    public string CellsJson { get; set; } = "[]";
    /// <summary>p mục tiêu (0–1) của mỗi mã đề; null = p trung bình của ngân hàng theo ma trận.</summary>
    public decimal? TargetP { get; set; }
    /// <summary>Câu nằm trong lượt thi đã nộp trong N ngày gần nhất được coi là đã lộ (Q29-5 a).</summary>
    public int ExposureDays { get; set; } = 365;
    public bool AllowExposed { get; set; }
    public int VariantCount { get; set; } = 1;
    /// <summary>Tối đa % câu trùng giữa hai mã đề (cảnh báo khi vượt; null = không giới hạn, chỉ tối ưu mềm — Q29-7 a).</summary>
    public int? MaxOverlapPercent { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
}
