using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Api.Services.Ai;
using Project.Application.Common;
using Project.Application.Services;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T28: gia sư AI "Vì sao em sai?". Học viên: trạng thái, hỏi gia sư cho một câu sai, ghi sự kiện (đo mức sử dụng) — quyền theo
/// quyền sở hữu phiên/lượt/sổ (kiểm trong <see cref="AiTutorService"/>). Giảng viên (QuestionManagement): xem / duyệt / ẩn bản tutor
/// của câu, xem mức sử dụng; chi phí chỉ Admin. Lỗi: AI_DISABLED (503), AI_TUTOR_LOCKED_EXAM / AI_TUTOR_NOT_REVEALED (403),
/// AI_TUTOR_NOT_WRONG / AI_UNSUPPORTED_TYPE / AI_TUTOR_INVALID_* (400), *_NOT_FOUND (404). Hết hạn mức / lỗi AI → 200 fallback.
/// </summary>
[ApiController]
[Authorize]
[DeadlockAsConflict]
[Route("web")]
public class AiTutorController : ControllerBase
{
    // Chống bấm liên tục: 10 lần gọi AI thật / phút / học viên; 60 lần ghi sự kiện / phút / học viên
    private static readonly PartitionedRateLimiter<string> AskLimiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    private static readonly PartitionedRateLimiter<string> EventLimiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    private readonly AiTutorService _tutor;
    private readonly BestEffortAudit _audit;
    public AiTutorController(AiTutorService tutor, BestEffortAudit audit) { _tutor = tutor; _audit = audit; }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private bool IsAdmin => User.HasClaim("level_id", "1");
    private ObjectResult Error(AiRequestException e) => StatusCode(e.Status, ApiResponse<string>.Fail(e.Code));

    /// <summary>FE dùng để quyết định có hiện thẻ không: tắt AI hoặc đang có lượt thi mở → không hiện.</summary>
    [HttpGet("ai/tutor/status")]
    public async Task<IActionResult> Status()
    {
        var me = Actor(); if (me == null) return Unauthorized();
        var locked = _tutor.Enabled && await _tutor.ExamOpenAsync(me.Value);
        return Ok(ApiResponse<object>.Ok(new { enabled = _tutor.Enabled, locked }));
    }

    [HttpPost("ai/tutor")]
    public async Task<IActionResult> Ask([FromBody] TutorRequest request, CancellationToken ct)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            return Ok(ApiResponse<TutorView>.Ok(await _tutor.GetAsync(me.Value, request, ct, () =>
            {
                using var lease = AskLimiter.AttemptAcquire(me.Value.ToString());
                return lease.IsAcquired;
            })));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("ai/tutor/events")]
    public async Task<IActionResult> Events([FromBody] TutorEventRequest request)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        using (var lease = EventLimiter.AttemptAcquire(me.Value.ToString()))
            if (!lease.IsAcquired) return StatusCode(429, ApiResponse<string>.Fail("AI_RATE_LIMITED"));
        try { return Ok(ApiResponse<object>.Ok(new { recorded = await _tutor.RecordEventsAsync(me.Value, request) })); }
        catch (AiRequestException e) { return Error(e); }
    }

    // ---------- Giảng viên ----------

    [HttpGet("questions/{questionId:int}/ai/tutor-hints")]
    [Authorize(Policy = "QuestionManagement")]
    public async Task<IActionResult> List(int questionId)
    {
        try { return Ok(ApiResponse<IReadOnlyList<TutorHintAdminView>>.Ok(await _tutor.ListAsync(questionId, IsAdmin))); }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("ai/tutor-hints/{id:guid}/approve")]
    [Authorize(Policy = "QuestionManagement")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] TutorHint? edited)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var questionId = await _tutor.ApproveAsync(id, edited, me.Value);
            await _audit.WriteAsync(User, "ai.tutor.approve", "AiArtifact", id.ToString(),
                $"Duyệt gia sư AI của câu #{questionId}{(edited != null ? " (có sửa)" : "")}");
            return Ok(ApiResponse<string>.Ok("approved", "Đã duyệt"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("ai/tutor-hints/{id:guid}/hide")]
    [Authorize(Policy = "QuestionManagement")]
    public async Task<IActionResult> Hide(Guid id)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var questionId = await _tutor.HideAsync(id, me.Value);
            await _audit.WriteAsync(User, "ai.tutor.hide", "AiArtifact", id.ToString(), $"Ẩn gia sư AI của câu #{questionId}");
            return Ok(ApiResponse<string>.Ok("hidden", "Đã ẩn"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("ai/tutor/usage")]
    [Authorize(Policy = "QuestionManagement")]
    public async Task<IActionResult> Usage([FromQuery] int? subjectId) =>
        Ok(ApiResponse<object>.Ok(await _tutor.UsageAsync(subjectId, IsAdmin)));
}
