using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Api.Services.Ai;
using Project.Application.Common;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T29: AI soạn nháp câu cho ô chương × mức độ (Q29-9 a), danh sách chờ duyệt, duyệt / bỏ (Q29-10 a) và hậu kiểm câu AI bằng
/// item analysis (Q29-11 a). Quyền ngân hàng câu (QuestionManagement, Q29-13 a); chi phí chỉ Admin thấy. Mã lỗi như T27 (AI_*) cộng
/// AI_DRAFT_INVALID / AI_DRAFT_NOTE_TOO_LONG / CHAPTER_INVALID / LEVEL_INVALID (400), SUBJECT_NOT_FOUND / AI_DRAFT_NOT_FOUND (404),
/// AI_DRAFT_NOT_PENDING (409). Audit không ghi nội dung câu.
/// </summary>
[ApiController]
[Authorize(Policy = "QuestionManagement")]
[DeadlockAsConflict]
[Route("web")]
public class AiQuestionDraftController : ControllerBase
{
    // Chống bấm liên tục: 6 lần gọi AI thật / phút / người (ngoài hạn mức ngày)
    private static readonly PartitionedRateLimiter<string> GenerateLimiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 6, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    private readonly AiQuestionDraftService _service;
    private readonly BestEffortAudit _audit;
    public AiQuestionDraftController(AiQuestionDraftService service, BestEffortAudit audit) { _service = service; _audit = audit; }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private bool IsAdmin => User.HasClaim("level_id", "1");
    private ObjectResult Error(AiRequestException e) => StatusCode(e.Status, ApiResponse<string>.Fail(e.Code));

    [HttpPost("subjects/{subjectId:int}/ai/question-drafts")]
    public async Task<IActionResult> Generate(int subjectId, [FromBody] AiQuestionDraftRequest? request, CancellationToken ct)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var result = await _service.GenerateAsync(subjectId, request, me.Value, IsAdmin, ct, () =>
            {
                using var lease = GenerateLimiter.AttemptAcquire(me.Value.ToString());
                return lease.IsAcquired;
            });
            await _audit.WriteAsync(User, "ai.question-draft", "Subject", subjectId.ToString(),
                $"AI soạn nháp câu môn #{subjectId}: tạo {result.Created.Count} câu ({string.Join(", ", result.Created.Select(x => "#" + x.QuestionId))}), " +
                $"bỏ {result.DroppedDuplicates} trùng, {result.DroppedInvalid} sai khuôn; model {result.Model}");
            return Ok(ApiResponse<AiQuestionDraftResult>.Ok(result, result.Created.Count == 0 ? "AI không tạo được câu mới (trùng ngân hàng)." : null));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("subjects/{subjectId:int}/ai/question-drafts")]
    public async Task<IActionResult> Pending(int subjectId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AiQuestionDraftItem>>.Ok(await _service.PendingAsync(subjectId, ct)));

    [HttpPost("questions/{questionId:int}/ai-draft/approve")]
    public async Task<IActionResult> Approve(int questionId)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var linked = await _service.ApproveAsync(questionId, me.Value);
            await _audit.WriteAsync(User, "ai.question-draft.approve", "Question", questionId.ToString(),
                $"Duyệt câu AI #{questionId}; gắn {linked} hiểu sai gợi ý");
            return Ok(ApiResponse<object>.Ok(new { questionId, linkedMisconceptions = linked }, "Đã duyệt câu"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("questions/{questionId:int}/ai-draft/discard")]
    public async Task<IActionResult> Discard(int questionId)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            await _service.DiscardAsync(questionId, me.Value);
            await _audit.WriteAsync(User, "ai.question-draft.discard", "Question", questionId.ToString(), $"Bỏ câu AI #{questionId}");
            return Ok(ApiResponse<string>.Ok("discarded", "Đã bỏ câu nháp"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("subjects/{subjectId:int}/ai/question-audit")]
    public async Task<IActionResult> Audit(int subjectId, CancellationToken ct)
    {
        try { return Ok(ApiResponse<AiQuestionAuditView>.Ok(await _service.AuditAsync(subjectId, ct))); }
        catch (AiRequestException e) { return Error(e); }
    }
}
