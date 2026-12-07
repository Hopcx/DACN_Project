namespace Project.Domain.Entities;

/// <summary>
/// To-be T26 (Q26-1 a): hồ sơ gia hạn thời gian của một học viên, áp dụng cho mọi lịch thi (và luyện thi thử — Q26-7).
/// Chỉ lưu con số + người đặt; KHÔNG lưu lý do/chẩn đoán (dữ liệu sức khỏe nhạy cảm — Luật 91/2025/QH15). Mỗi lần đổi ghi audit.
/// </summary>
public class StudentAccommodation
{
    public Guid UserId { get; set; }
    public int ExtraTimePercent { get; set; }   // 0 / 25 / 50 / 100 (Q26-2 a)
    public Guid UpdatedBy { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
