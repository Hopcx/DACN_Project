using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Api.Services;
using Project.Application.Common;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T25 (Q25-7 a): giám sát &amp; liêm chính cho giáo viên lớp (và admin) — danh sách lượt theo lịch, dòng thời gian,
/// "cho làm tiếp trên thiết bị mới" (gỡ khóa phiên), "đề nghị hủy" (chỉ ghi nhận; hủy kết quả vẫn chỉ admin).
/// Giáo viên chỉ thấy lượt của học viên đang thuộc lớp mình, ở lịch đã gán cho lớp đó.
/// </summary>
[ApiController]
[Authorize(Policy = "Teacher")]
public sealed class IntegrityController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    private readonly ScheduleWriteGuard _guard;
    private readonly AuditWriter _audit;
    private readonly IntegrityOptions _integrity;
    private const int MaxTimeline = 2000;

    public IntegrityController(ProjectDACNDbContext db, ScheduleWriteGuard guard, AuditWriter audit, IntegrityOptions integrity)
    { _db = db; _guard = guard; _audit = audit; _integrity = integrity; }

    private bool IsAdmin => User.HasClaim("level_id", "1");
    private Guid? Me() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;

    private IQueryable<ExamAttempt> Visible(Guid me)
    {
        var admin = IsAdmin;
        return _db.ExamAttempts.Where(x => admin || _db.ClassExamSchedules.Any(link => link.ExamScheduleId == x.ExamScheduleId &&
            link.Class.TeacherId == me && link.Class.ClassUsers.Any(member => member.UserId == x.UserId && member.Status == 1)));
    }

    [HttpGet("/web/teacher/classes/{classId:int}/integrity")]
    public async Task<IActionResult> ClassAttempts(int classId, [FromQuery] int? scheduleId = null)
    {
        var me = Me(); if (me == null) return Unauthorized();
        var admin = IsAdmin;
        if (!await _db.Classes.AnyAsync(x => x.Id == classId && (admin || x.TeacherId == me)))
            return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var schedules = await _db.ClassExamSchedules.AsNoTracking().Where(x => x.ClassId == classId)
            .OrderByDescending(x => x.ExamSchedule.StartTime)
            .Select(x => new { id = x.ExamScheduleId, title = x.ExamSchedule.Title, securityLevel = x.ExamSchedule.SecurityLevel,
                startTime = x.ExamSchedule.StartTime, endTime = x.ExamSchedule.EndTime, roomName = x.ExamSchedule.Room != null ? x.ExamSchedule.Room.Name : null })
            .ToListAsync();
        if (scheduleId.HasValue && schedules.All(x => x.id != scheduleId.Value))
            return NotFound(ApiResponse<string>.Fail("SCHEDULE_NOT_IN_CLASS"));
        var scheduleIds = scheduleId.HasValue ? [scheduleId.Value] : schedules.Select(x => x.id).ToList();
        var rows = await (from attempt in _db.ExamAttempts.AsNoTracking()
            where scheduleIds.Contains(attempt.ExamScheduleId) &&
                  _db.ClassUsers.Any(member => member.ClassId == classId && member.UserId == attempt.UserId && member.Status == 1)
            join user in _db.Users.AsNoTracking() on attempt.UserId equals user.Id
            orderby attempt.IntegrityFlags == null, attempt.StartedAtUtc descending
            select new {
                attempt.Id, attempt.UserId, user.UserName, user.FullName, attempt.ExamScheduleId, attempt.State,
                attempt.StartedAtUtc, attempt.FinishedAtUtc, attempt.IntegrityFlags, attempt.ClientEventCount, attempt.ClientEventOverflow,
                attempt.ExtraTimePercent, attempt.ExtraMinutesGranted,   // To-be T26
                SessionBound = attempt.SessionKeyHash != null,
                Voided = attempt.Submission != null && attempt.Submission.VoidedAtUtc != null,
                VisibilityCount = _db.AttemptVisibilityEvents.Count(v => v.AttemptId == attempt.Id && v.IsCounted),
                VoidRequested = _db.AttemptIntegrityEvents.Any(e => e.AttemptId == attempt.Id && e.Kind == "voidRequested")
            }).Take(1000).ToListAsync();
        var items = rows.Select(x => new {
            attemptId = x.Id, userId = x.UserId, userName = x.UserName, fullName = x.FullName, scheduleId = x.ExamScheduleId,
            state = x.Voided ? "voided" : x.State, startedAt = Utc(x.StartedAtUtc), finishedAt = Utc(x.FinishedAtUtc),
            needsReview = x.IntegrityFlags != null, integrityFlags = IntegrityRules.ParseFlags(x.IntegrityFlags),
            visibilityCount = x.VisibilityCount, clientEventCount = x.ClientEventCount + x.ClientEventOverflow,
            sessionBound = x.SessionBound, voidRequested = x.VoidRequested,
            extraTimePercent = x.ExtraTimePercent, extraMinutesGranted = x.ExtraMinutesGranted   // To-be T26
        }).ToList();
        return Ok(ApiResponse<object>.Ok(new {
            classId, scheduleId, schedules, items,
            thresholds = new { tabSwitches = _integrity.FlagTabSwitches, hiddenSeconds = _integrity.FlagHiddenSeconds, pastes = _integrity.FlagPastes, ipChanges = _integrity.FlagIpChanges }
        }));
    }

    [HttpGet("/web/integrity/attempts/{id:guid}")]
    public async Task<IActionResult> Timeline(Guid id)
    {
        var me = Me(); if (me == null) return Unauthorized();
        var attempt = await (from row in Visible(me.Value).AsNoTracking()
            where row.Id == id
            join user in _db.Users.AsNoTracking() on row.UserId equals user.Id
            join schedule in _db.ExamSchedules.AsNoTracking() on row.ExamScheduleId equals schedule.Id
            select new {
                row.Id, row.UserId, user.UserName, user.FullName, row.ExamScheduleId, ScheduleTitle = schedule.Title,
                schedule.SecurityLevel, RoomName = schedule.Room != null ? schedule.Room.Name : null,
                row.State, row.StartedAtUtc, row.DeadlineUtc, row.FinishedAtUtc, row.IntegrityFlags, row.LastIp,
                row.ClientEventCount, row.ClientEventOverflow, SessionBound = row.SessionKeyHash != null,
                row.ExtraTimePercent, row.ExtraMinutesGranted,   // To-be T26
                Voided = row.Submission != null && row.Submission.VoidedAtUtc != null
            }).FirstOrDefaultAsync();
        if (attempt == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var events = await _db.AttemptIntegrityEvents.AsNoTracking().Where(x => x.AttemptId == id)
            .OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.Id).Take(MaxTimeline)
            .Select(x => new { x.Id, x.Kind, x.Source, x.ClientAtUtc, x.RecordedAtUtc, x.Ip, x.DetailJson, x.ActorUserId }).ToListAsync();
        // Tóm tắt tính trên TOÀN BỘ nhật ký (cột gọn) — khớp cờ đã lưu; chỉ danh sách trả về bị cắt ở MaxTimeline (review T25 #6)
        var all = await _db.AttemptIntegrityEvents.AsNoTracking().Where(x => x.AttemptId == id)
            .Select(x => new IntegrityEventRow(x.Kind, x.Source, x.RecordedAtUtc, x.Kind == "visible" ? x.DetailJson : null)).ToListAsync();
        var totalEvents = all.Count;
        var tabSwitches = await _db.AttemptVisibilityEvents.CountAsync(x => x.AttemptId == id && x.IsCounted);
        var summary = IntegrityRules.Summarize(all, tabSwitches, _integrity.Thresholds);
        var actorIds = events.Where(x => x.ActorUserId != null).Select(x => x.ActorUserId!.Value).Distinct().ToList();
        var actors = await _db.Users.AsNoTracking().Where(x => actorIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.FullName);
        return Ok(ApiResponse<object>.Ok(new {
            attempt = new {
                attemptId = attempt.Id, userId = attempt.UserId, userName = attempt.UserName, fullName = attempt.FullName,
                scheduleId = attempt.ExamScheduleId, scheduleTitle = attempt.ScheduleTitle, securityLevel = attempt.SecurityLevel,
                roomName = attempt.RoomName, state = attempt.Voided ? "voided" : attempt.State,
                startedAt = Utc(attempt.StartedAtUtc), deadline = Utc(attempt.DeadlineUtc), finishedAt = Utc(attempt.FinishedAtUtc),
                lastIp = attempt.LastIp, sessionBound = attempt.SessionBound,
                clientEventCount = attempt.ClientEventCount, clientEventOverflow = attempt.ClientEventOverflow,
                extraTimePercent = attempt.ExtraTimePercent, extraMinutesGranted = attempt.ExtraMinutesGranted,   // To-be T26
                maxExtraMinutes = AttemptTiming.MaxGrantedTotalMinutes
            },
            summary = new {
                counts = summary.Counts, tabSwitches = summary.TabSwitches, hiddenSeconds = summary.HiddenSeconds, pastes = summary.Pastes,
                otherDevices = summary.OtherDevices, ipChanges = summary.IpChanges, ipBlocked = summary.IpBlocked,
                voidRequested = summary.VoidRequested, flags = summary.Flags
            },
            totalEvents, truncated = totalEvents > events.Count,
            events = events.Select(x => new {
                id = x.Id, kind = x.Kind, source = x.Source, clientAt = Utc(x.ClientAtUtc), recordedAt = Utc(x.RecordedAtUtc),
                ip = x.Ip, detail = x.DetailJson, actorUserId = x.ActorUserId,
                actorName = x.ActorUserId.HasValue ? actors.GetValueOrDefault(x.ActorUserId.Value) : null
            })
        }));
    }

    /// <summary>Gỡ khóa phiên: thiết bị mở bài tiếp theo (Start/GET) được cấp khóa mới. Chỉ lượt đang làm.</summary>
    [HttpPost("/web/integrity/attempts/{id:guid}/rebind")]
    public async Task<IActionResult> Rebind(Guid id, [FromBody] IntegrityActionRequest request)
    {
        var me = Me(); if (me == null) return Unauthorized();
        var reason = request.Reason?.Trim();
        if (reason is { Length: > 500 }) return BadRequest(ApiResponse<string>.Fail("REASON_TOO_LONG"));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Visible(me.Value).FirstOrDefaultAsync(x => x.Id == id);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        if (row.State != "inProgress" || AttemptTiming.IsExpired(DateTime.UtcNow, row.DeadlineUtc))
            return Conflict(ApiResponse<string>.Fail("ATTEMPT_CLOSED"));
        row.SessionKeyHash = null;
        IntegrityLog.Add(_db, row.Id, "rebound", null, new { reason }, me);
        _audit.Add(User, "integrity.rebind", "ExamAttempt", row.Id.ToString(),
            $"Cho làm tiếp trên thiết bị mới{(string.IsNullOrEmpty(reason) ? "" : ": " + reason)}");
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { attemptId = id, sessionBound = false }));
    }

    /// <summary>
    /// To-be T26 (Q26-5 a): cộng giờ cho một lượt đang làm khi có sự cố (mất điện, hỏng máy). 1–60 phút mỗi lần, tổng ≤ 120;
    /// lý do bắt buộc. Hạn nộp mới có thể quá giờ đóng lịch. Ghi sự kiện "timeExtended" + audit.
    /// </summary>
    [HttpPost("/web/integrity/attempts/{id:guid}/extend")]
    public async Task<IActionResult> Extend(Guid id, [FromBody] ExtendAttemptRequest request)
    {
        var me = Me(); if (me == null) return Unauthorized();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) return BadRequest(ApiResponse<string>.Fail("REASON_REQUIRED"));
        if (request.Minutes is not (>= AttemptTiming.MinGrantMinutes and <= AttemptTiming.MaxGrantMinutes))
            return BadRequest(ApiResponse<string>.Fail("INVALID_EXTEND_MINUTES"));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Visible(me.Value).FirstOrDefaultAsync(x => x.Id == id);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var now = DateTime.UtcNow;
        if (row.State != "inProgress" || AttemptTiming.IsExpired(now, row.DeadlineUtc))
            return Conflict(ApiResponse<string>.Fail("ATTEMPT_CLOSED"));
        var minutes = request.Minutes.Value;
        var extended = AttemptTiming.Extend(Utc(row.DeadlineUtc), row.ExtraMinutesGranted, minutes);
        if (extended == null)
            return Conflict(new ApiResponse<object> { Success = false, Message = "EXTEND_LIMIT_REACHED",
                Data = new { grantedMinutes = row.ExtraMinutesGranted, maxMinutes = AttemptTiming.MaxGrantedTotalMinutes } });
        var previous = Utc(row.DeadlineUtc);
        row.DeadlineUtc = extended.Value;
        row.ExtraMinutesGranted += minutes;
        IntegrityLog.Add(_db, row.Id, "timeExtended", null,
            new { minutes, reason, from = previous, to = extended.Value, total = row.ExtraMinutesGranted }, me, now);
        _audit.Add(User, "attempt.extend", "ExamAttempt", row.Id.ToString(), $"Cộng {minutes} phút (tổng {row.ExtraMinutesGranted}): {reason}");
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { attemptId = id, deadline = extended.Value, extraMinutesGranted = row.ExtraMinutesGranted }));
    }

    /// <summary>Đề nghị admin hủy kết quả — chỉ ghi nhận (sự kiện + audit), không đổi điểm.</summary>
    [HttpPost("/web/integrity/attempts/{id:guid}/void-request")]
    public async Task<IActionResult> VoidRequest(Guid id, [FromBody] IntegrityActionRequest request)
    {
        var me = Me(); if (me == null) return Unauthorized();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) return BadRequest(ApiResponse<string>.Fail("REASON_REQUIRED"));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Visible(me.Value).Include(x => x.Submission).FirstOrDefaultAsync(x => x.Id == id);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        if (row.Submission?.VoidedAtUtc != null) return Conflict(ApiResponse<string>.Fail("ATTEMPT_ALREADY_VOIDED"));
        IntegrityLog.Add(_db, row.Id, "voidRequested", null, new { reason }, me);
        _audit.Add(User, "integrity.voidRequest", "ExamAttempt", row.Id.ToString(), $"Đề nghị hủy kết quả: {reason}");
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { attemptId = id, voidRequested = true }));
    }
}

public sealed record IntegrityActionRequest(string? Reason);
public sealed record ExtendAttemptRequest(int? Minutes, string? Reason);   // To-be T26
