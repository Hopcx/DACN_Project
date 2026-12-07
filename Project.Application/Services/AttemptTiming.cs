namespace Project.Application.Services;

public static class AttemptTiming
{
    // To-be T26 (Q26-2 a): các mức gia hạn hợp lệ; (Q26-5 a): cộng giờ mỗi lần 1–60 phút, tổng ≤ 120 phút mỗi lượt
    public static readonly IReadOnlyList<int> ExtraTimeLevels = [0, 25, 50, 100];
    public const int MinGrantMinutes = 1;
    public const int MaxGrantMinutes = 60;
    public const int MaxGrantedTotalMinutes = 120;

    public static bool IsValidExtraPercent(int percent) => ExtraTimeLevels.Contains(percent);

    // The caller supplies server UTC; tests can pass an exact boundary instant.
    public static bool IsExpired(DateTime serverNowUtc, DateTime deadlineUtc) => serverNowUtc >= deadlineUtc;

    public static bool CanStart(DateTime nowUtc, DateTime startUtc, DateTime endUtc) =>
        startUtc <= nowUtc && nowUtc < endUtc;

    /// <summary>To-be T26: số phút gia hạn = ceil(thời lượng × %).</summary>
    public static int ExtraMinutes(int durationMinutes, int extraPercent)
    {
        if (durationMinutes <= 0) throw new ArgumentOutOfRangeException(nameof(durationMinutes));
        if (!IsValidExtraPercent(extraPercent)) throw new ArgumentOutOfRangeException(nameof(extraPercent));
        return (int)Math.Ceiling(durationMinutes * extraPercent / 100m);
    }

    /// <summary>
    /// Hạn nộp = min(bắt đầu + thời lượng + gia hạn, giờ đóng lịch + gia hạn) (Q26-3 a): học viên được gia hạn có thể làm quá giờ
    /// đóng lịch nhưng tối đa đúng phần cộng thêm. Không gia hạn → như cũ min(bắt đầu + thời lượng, giờ đóng lịch).
    /// </summary>
    public static DateTime Deadline(DateTime startedUtc, int durationMinutes, DateTime scheduleEndUtc, int extraPercent = 0)
    {
        var extra = TimeSpan.FromMinutes(ExtraMinutes(durationMinutes, extraPercent));
        var durationEnd = startedUtc.AddMinutes(durationMinutes) + extra;
        var windowEnd = scheduleEndUtc + extra;
        return durationEnd < windowEnd ? durationEnd : windowEnd;
    }

    /// <summary>To-be T26 (Q26-5 a): cộng giờ khi có sự cố. Trả null nếu số phút sai hoặc vượt tổng cho phép.</summary>
    public static DateTime? Extend(DateTime deadlineUtc, int alreadyGrantedMinutes, int minutes) =>
        minutes is < MinGrantMinutes or > MaxGrantMinutes || alreadyGrantedMinutes + minutes > MaxGrantedTotalMinutes
            ? null : deadlineUtc.AddMinutes(minutes);
}
