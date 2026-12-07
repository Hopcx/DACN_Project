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
/// To-be T26 (Q26-1/2/6 a): hồ sơ gia hạn thời gian của học viên. Giáo viên của lớp (chỉ cho học viên đang thuộc lớp mình) và
/// quản trị viên đặt mức 0/25/50/100 %. Một hồ sơ cho mỗi học viên, dùng cho mọi lịch thi; lượt đang làm giữ mức đã chụp.
/// Không nhận lý do/chẩn đoán (dữ liệu sức khỏe nhạy cảm). Mỗi lần đổi ghi audit.
/// </summary>
[ApiController]
[Authorize(Policy = "Teacher")]
[DeadlockAsConflict]   // Review T26 #4: hai lần đặt đầu tiên đồng thời (Serializable) → 409 thay vì 500
public sealed class AccommodationController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    private readonly AuditWriter _audit;

    public AccommodationController(ProjectDACNDbContext db, AuditWriter audit) { _db = db; _audit = audit; }

    private bool IsAdmin => User.HasClaim("level_id", "1");
    private Guid? Me() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private Task<bool> CanManageAsync(int classId, Guid me)
    {
        var admin = IsAdmin;
        return _db.Classes.AnyAsync(x => x.Id == classId && (admin || x.TeacherId == me));
    }

    [HttpGet("/web/teacher/classes/{classId:int}/accommodations")]
    public async Task<IActionResult> List(int classId)
    {
        var me = Me(); if (me == null) return Unauthorized();
        if (!await CanManageAsync(classId, me.Value)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var admin = IsAdmin; var actor = me.Value;
        var rows = await (from member in _db.ClassUsers.AsNoTracking()
            where member.ClassId == classId && member.Status == 1
            join user in _db.Users.AsNoTracking() on member.UserId equals user.Id
            join acc in _db.StudentAccommodations.AsNoTracking() on member.UserId equals acc.UserId into accs
            from acc in accs.DefaultIfEmpty()
            orderby user.FullName, user.UserName
            select new {
                userId = member.UserId, userName = user.UserName, fullName = user.FullName,
                extraTimePercent = acc == null ? 0 : acc.ExtraTimePercent,
                updatedAtUtc = acc == null ? (DateTime?)null : acc.UpdatedAtUtc,
                // Review T26 #2: mức khác 0 do người khác đặt → chỉ người đó hoặc admin được đổi
                editable = admin || acc == null || acc.ExtraTimePercent == 0 || acc.UpdatedBy == actor
            }).Take(1000).ToListAsync();
        return Ok(ApiResponse<object>.Ok(new {
            classId, levels = AttemptTiming.ExtraTimeLevels,
            items = rows.Select(x => new { x.userId, x.userName, x.fullName, x.extraTimePercent, x.editable,
                updatedAt = x.updatedAtUtc.HasValue ? DateTime.SpecifyKind(x.updatedAtUtc.Value, DateTimeKind.Utc) : (DateTime?)null })
        }));
    }

    [HttpPut("/web/teacher/classes/{classId:int}/accommodations/{userId:guid}")]
    public async Task<IActionResult> Set(int classId, Guid userId, [FromBody] SetAccommodationRequest request)
    {
        var me = Me(); if (me == null) return Unauthorized();
        if (request.ExtraTimePercent is not { } percent || !AttemptTiming.IsValidExtraPercent(percent))
            return BadRequest(ApiResponse<string>.Fail("INVALID_EXTRA_TIME"));
        if (!await CanManageAsync(classId, me.Value)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        if (!await _db.ClassUsers.AnyAsync(x => x.ClassId == classId && x.UserId == userId && x.Status == 1))
            return NotFound(ApiResponse<string>.Fail("STUDENT_NOT_IN_CLASS"));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var row = await _db.StudentAccommodations.FirstOrDefaultAsync(x => x.UserId == userId);
        var previous = row?.ExtraTimePercent ?? 0;
        // Review T26 #2: hồ sơ dùng chung mọi lớp — giáo viên khác không được ghi đè mức khác 0 người khác đã đặt (admin thì được)
        if (previous != percent && !IsAdmin && row is { ExtraTimePercent: > 0 } && row.UpdatedBy != me.Value)
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<string>.Fail("ACCOMMODATION_SET_BY_OTHER"));
        var now = DateTime.UtcNow;
        if (previous != percent)
        {
            if (row == null)
                _db.StudentAccommodations.Add(new StudentAccommodation { UserId = userId, ExtraTimePercent = percent, UpdatedBy = me.Value, UpdatedAtUtc = now });
            else { row.ExtraTimePercent = percent; row.UpdatedBy = me.Value; row.UpdatedAtUtc = now; }
            _audit.Add(User, "accommodation.set", "User", userId.ToString(), $"Gia hạn thời gian {previous}% → {percent}% (lớp {classId})");
            await _db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { userId, extraTimePercent = percent, changed = previous != percent }));
    }
}

public sealed record SetAccommodationRequest(int? ExtraTimePercent);
