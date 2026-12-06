namespace Project.Domain.Entities;

/// <summary>
/// To-be T24 (Q24-1 a): một "hiểu sai khái niệm" thuộc một môn (có thể gắn thêm chương). Tên không trùng trong môn sau chuẩn hóa
/// (như Tag). Status: 1 hoạt động, 0 tạm ngừng, 255 đã ẩn. Đang được phương án dùng thì không xóa được, chỉ ẩn.
/// </summary>
public class Misconception
{
    public int Id { get; set; }
    public int SubjectId { get; set; }
    public int? ChapterId { get; set; }
    public string Name { get; set; } = null!;
    public string NormalizedName { get; set; } = null!;
    public string? Description { get; set; }
    public byte Status { get; set; } = 1;
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>
/// To-be T24 (Q24-2 a): liên kết một phương án SAI (câu loại 1–3) với tối đa một hiểu sai. Xóa phương án thì xóa liên kết (cascade);
/// sửa câu chưa dùng (đáp án tạo lại) thì liên kết được giữ theo nội dung phương án trùng khớp (Q24-3 a).
/// </summary>
public class AnswerMisconception
{
    public int AnswerId { get; set; }
    public int MisconceptionId { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? CreatedAt { get; set; }

    public virtual Answer Answer { get; set; } = null!;
    public virtual Misconception Misconception { get; set; } = null!;
}

/// <summary>Phương án cũ có liên kết (trước khi sửa câu).</summary>
public sealed record MisconceptionCarryOld(string Content, bool IsCorrect, int MisconceptionId);

/// <summary>
/// To-be T24 (Q24-3 a): sửa câu chưa dùng làm đáp án bị xóa và tạo lại → liên kết giữ cho phương án mới còn SAI có nội dung trùng khớp
/// (so sau trim, phân biệt hoa thường); mỗi liên kết cũ dùng một lần theo thứ tự. Chỉ câu loại 1–3. Hàm thuần.
/// </summary>
public static class MisconceptionCarry
{
    public static bool IsLinkableType(int questionTypeId) => questionTypeId is 1 or 2 or 3;

    /// <returns>Hiểu sai giữ lại cho từng phương án mới (null = không gắn). Loại câu không gắn được → toàn null.</returns>
    public static IReadOnlyList<int?> Carry(IReadOnlyList<MisconceptionCarryOld> old, IReadOnlyList<(string Content, bool IsCorrect)> next,
        int questionTypeId)
    {
        var result = new int?[next.Count];
        if (!IsLinkableType(questionTypeId)) return result;
        var pool = old.Where(x => !x.IsCorrect).Select(x => (Key: (x.Content ?? string.Empty).Trim(), x.MisconceptionId)).ToList();
        for (var i = 0; i < next.Count; i++)
        {
            if (next[i].IsCorrect) continue;
            var key = (next[i].Content ?? string.Empty).Trim();
            var index = pool.FindIndex(x => string.Equals(x.Key, key, StringComparison.Ordinal));
            if (index < 0) continue;
            result[i] = pool[index].MisconceptionId;
            pool.RemoveAt(index);
        }
        return result;
    }
}
