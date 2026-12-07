namespace Project.Application.Services;

/// <summary>
/// To-be T26 (Q26-9 a): mô tả ảnh (alt text) theo từng lần gắn media vào câu hỏi / đoạn dùng chung. Ảnh gắn mới bắt buộc có mô tả
/// (1–250 ký tự sau khi bỏ khoảng trắng hai đầu); âm thanh không bắt buộc. Ảnh cũ chưa có mô tả vẫn dùng được, được gắn nhãn.
/// </summary>
public static class MediaAltText
{
    public const int MaxLength = 250;

    /// <summary>Chuẩn hóa; trả mã lỗi (MEDIA_ALT_REQUIRED / MEDIA_ALT_TOO_LONG) hoặc null nếu hợp lệ.</summary>
    public static string? Validate(string kind, string? input, bool required, out string? normalized)
    {
        normalized = string.IsNullOrWhiteSpace(input) ? null : input.Trim();
        if (normalized is { Length: > MaxLength }) return "MEDIA_ALT_TOO_LONG";
        if (normalized == null && required && kind == "image") return "MEDIA_ALT_REQUIRED";
        return null;
    }

    public static bool IsMissing(string kind, string? altText) => kind == "image" && string.IsNullOrWhiteSpace(altText);
}
