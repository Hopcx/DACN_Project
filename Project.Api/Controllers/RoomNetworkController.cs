using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Api.Services;
using Project.Application.Common;
using Project.Application.Services;
using Project.Infrastructure.Persistence;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T25 (Q25-5 a): dải mạng được phép của phòng máy (≤ 20 CIDR IPv4/IPv6). Lịch mức "Phòng máy" gắn phòng này chặn
/// bắt đầu/lưu/nộp từ IP ngoài dải. Để trống = không giới hạn. Tách khỏi RoomService để không đụng luồng phòng cũ.
/// </summary>
[ApiController]
[Authorize(Policy = "ScheduleManagement")]
[Route("web/rooms/{id:int}/networks")]
public sealed class RoomNetworkController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    private readonly AuditWriter _audit;
    public RoomNetworkController(ProjectDACNDbContext db, AuditWriter audit) { _db = db; _audit = audit; }

    [HttpGet]
    public async Task<IActionResult> Get(int id)
    {
        var room = await _db.Rooms.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.Name, x.AllowedNetworks }).FirstOrDefaultAsync();
        if (room == null) return NotFound(ApiResponse<string>.Fail("Phòng thi không tồn tại"));
        return Ok(ApiResponse<object>.Ok(new { roomId = room.Id, name = room.Name, allowedNetworks = room.AllowedNetworks,
            yourIp = IntegrityLog.RemoteIp(HttpContext) }));
    }

    [HttpPut]
    public async Task<IActionResult> Put(int id, [FromBody] RoomNetworksRequest request)
    {
        if ((request.AllowedNetworks?.Length ?? 0) > 4000) return BadRequest(ApiResponse<string>.Fail("Danh sách dải mạng quá dài"));
        if (!IntegrityRules.TryNormalizeNetworks(request.AllowedNetworks, out var normalized, out var error))
            return BadRequest(ApiResponse<string>.Fail(error!));
        var room = await _db.Rooms.FirstOrDefaultAsync(x => x.Id == id);
        if (room == null) return NotFound(ApiResponse<string>.Fail("Phòng thi không tồn tại"));
        // Đang có lượt Phòng máy làm dở trên phòng này: sửa nhầm có thể khóa cả phòng giữa giờ thi → phải xác nhận force (review T25 #5)
        var now = DateTime.UtcNow;
        var live = await _db.ExamAttempts.CountAsync(x => x.State == "inProgress" && x.DeadlineUtc > now &&
            _db.ExamSchedules.Any(s => s.Id == x.ExamScheduleId && s.RoomId == id && s.SecurityLevel == IntegrityRules.LevelLab));
        if (live > 0 && request.Force != true && normalized != room.AllowedNetworks)
            return Conflict(new ApiResponse<object> { Success = false, Message = "ROOM_IN_USE_BY_LAB_EXAM", Data = new { inProgressAttempts = live } });
        var before = room.AllowedNetworks;
        room.AllowedNetworks = normalized;
        _audit.Add(User, "room.networks", "Room", id.ToString(),
            $"{before ?? "(không giới hạn)"} → {normalized ?? "(không giới hạn)"}{(live > 0 ? $" (đang thi: {live} lượt)" : "")}");
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<object>.Ok(new { roomId = id, allowedNetworks = normalized }));
    }
}

public sealed record RoomNetworksRequest(string? AllowedNetworks, bool? Force = null);
