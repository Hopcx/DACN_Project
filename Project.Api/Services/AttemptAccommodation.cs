using Microsoft.EntityFrameworkCore;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

/// <summary>To-be T26: đọc hồ sơ gia hạn và kiểm "lịch đã kết thúc thật" (không còn lượt được gia hạn đang làm).</summary>
public static class AttemptAccommodation
{
    public static async Task<int> PercentAsync(ProjectDACNDbContext db, Guid userId, CancellationToken ct = default) =>
        await db.StudentAccommodations.AsNoTracking().Where(x => x.UserId == userId).Select(x => x.ExtraTimePercent)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Còn lượt đang làm của lịch mà hạn nộp sau <paramref name="nowUtc"/> (Q26-3 a: được gia hạn nên quá giờ đóng lịch).
    /// Các cổng "lịch đã kết thúc" (xem lại đáp án, sổ lỗi, phân tích, thẻ ôn, xếp hạng) chờ tới khi hết lượt này.
    /// </summary>
    public static Task<bool> LiveAfterAsync(ProjectDACNDbContext db, int scheduleId, DateTime nowUtc, CancellationToken ct = default) =>
        db.ExamAttempts.AnyAsync(a => a.ExamScheduleId == scheduleId && a.State == "inProgress" && a.DeadlineUtc > nowUtc, ct);
}
