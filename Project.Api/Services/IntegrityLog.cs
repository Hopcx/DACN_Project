using Microsoft.EntityFrameworkCore;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

/// <summary>
/// To-be T25: ghi nhật ký liêm chính của lượt thi và tính lại cờ "cần xem" (ExamAttempts.IntegrityFlags).
/// Chỉ Add vào DbContext; caller lưu trong transaction của chính mình (đã giữ ScheduleWriteGuard).
/// </summary>
public static class IntegrityLog
{
    public const string Server = "server";
    public const string Client = "client";

    public static AttemptIntegrityEvent Add(ProjectDACNDbContext db, Guid attemptId, string kind, string? ip, object? detail = null,
        Guid? actorUserId = null, DateTime? nowUtc = null)
    {
        var row = new AttemptIntegrityEvent
        {
            AttemptId = attemptId, Kind = kind, Source = Server, RecordedAtUtc = nowUtc ?? DateTime.UtcNow,
            Ip = Ip(ip), DetailJson = IntegrityRules.Detail(detail), ActorUserId = actorUserId
        };
        db.AttemptIntegrityEvents.Add(row);
        return row;
    }

    /// <summary>Sự kiện lặp (save, otherDevice, ipBlocked) chỉ ghi tối đa 1 lần mỗi <paramref name="window"/>.</summary>
    public static async Task<bool> AddThrottledAsync(ProjectDACNDbContext db, Guid attemptId, string kind, string? ip, object? detail,
        DateTime nowUtc, TimeSpan window)
    {
        var since = nowUtc - window;
        if (Pending(db, attemptId).Any(x => x.Kind == kind && x.RecordedAtUtc >= since) ||
            await db.AttemptIntegrityEvents.AnyAsync(x => x.AttemptId == attemptId && x.Kind == kind && x.RecordedAtUtc >= since))
            return false;
        Add(db, attemptId, kind, ip, detail, null, nowUtc);
        return true;
    }

    /// <summary>Tính lại cờ từ nhật ký đã lưu + sự kiện đang chờ lưu; bộ đếm rời tab lấy từ bảng cũ (cùng con số học viên thấy).</summary>
    public static async Task RefreshFlagsAsync(ProjectDACNDbContext db, ExamAttempt attempt, IntegrityThresholds thresholds)
    {
        // Chỉ đọc các loại ảnh hưởng tới cờ (không đọc save/blur/copy/start…) — review T25 #1
        var kinds = IntegrityRules.FlagKinds.ToList();
        var events = await db.AttemptIntegrityEvents.AsNoTracking().Where(x => x.AttemptId == attempt.Id && kinds.Contains(x.Kind))
            .Select(x => new IntegrityEventRow(x.Kind, x.Source, x.RecordedAtUtc, x.DetailJson)).ToListAsync();
        events.AddRange(Pending(db, attempt.Id).Where(x => IntegrityRules.AffectsFlags(x.Kind)).Select(x => new IntegrityEventRow(x.Kind, x.Source, x.RecordedAtUtc, x.DetailJson)));
        var tabSwitches = await db.AttemptVisibilityEvents.CountAsync(x => x.AttemptId == attempt.Id && x.IsCounted) +
            db.ChangeTracker.Entries<AttemptVisibilityEvent>()
                .Count(x => x.State == EntityState.Added && x.Entity.AttemptId == attempt.Id && x.Entity.IsCounted);
        attempt.IntegrityFlags = IntegrityRules.FlagsText(IntegrityRules.Summarize(events, tabSwitches, thresholds).Flags);
    }

    public static string? Ip(string? ip) => string.IsNullOrEmpty(ip) ? null : ip.Length <= 45 ? ip : ip[..45];

    public static string? RemoteIp(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address == null) return null;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return Ip(address.ToString());
    }

    private static IEnumerable<AttemptIntegrityEvent> Pending(ProjectDACNDbContext db, Guid attemptId) =>
        db.ChangeTracker.Entries<AttemptIntegrityEvent>()
            .Where(x => x.State == EntityState.Added && x.Entity.AttemptId == attemptId).Select(x => x.Entity);
}
