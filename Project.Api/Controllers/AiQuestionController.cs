using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Api.Services.Ai;
using Project.Application.Common;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T27: AI soạn nháp lời giải từng phương án (giảng viên duyệt) và sửa tay lời giải phương án. Quyền như ngân hàng câu
/// (QuestionManagement); thống kê chi phí chỉ Admin. Lỗi trả mã ổn định: AI_DISABLED (503), AI_BUDGET_EXCEEDED / AI_DAILY_LIMIT /
/// AI_RATE_LIMITED (429), AI_REFUSED (422), AI_BAD_OUTPUT / AI_TRUNCATED / AI_UPSTREAM / AI_TIMEOUT (502), AI_ARTIFACT_* (404/409).
/// Audit không ghi nội dung câu hay lời giải.
/// </summary>
[ApiController]
[Authorize(Policy = "QuestionManagement")]
[DeadlockAsConflict]
[Route("web")]
public class AiQuestionController : ControllerBase
{
    // Chống bấm liên tục: 6 lần sinh / phút / người (ngoài hạn mức ngày)
    private static readonly PartitionedRateLimiter<string> GenerateLimiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 6, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    private readonly AiExplanationStore _store;
    private readonly BestEffortAudit _audit;
    public AiQuestionController(AiExplanationStore store, BestEffortAudit audit) { _store = store; _audit = audit; }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private bool IsAdmin => User.HasClaim("level_id", "1");

    private ObjectResult Error(AiRequestException e) => StatusCode(e.Status, ApiResponse<string>.Fail(e.Code));

    [HttpGet("ai/status")]
    public async Task<IActionResult> Status()
    {
        var me = Actor(); if (me == null) return Unauthorized();
        return Ok(ApiResponse<AiStatusView>.Ok(await _store.StatusAsync(me.Value, IsAdmin)));
    }

    [HttpPost("questions/{questionId:int}/ai/option-explanations")]
    public async Task<IActionResult> Generate(int questionId, CancellationToken ct)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            // Cửa sổ cố định: lease không trả lại lượt khi dispose — chỉ đếm lượt sắp gọi AI thật (sau cache)
            var view = await _store.GenerateAsync(questionId, me.Value, ct, () =>
            {
                using var lease = GenerateLimiter.AttemptAcquire(me.Value.ToString());
                return lease.IsAcquired;
            });
            if (!view.Cached)
                await _audit.WriteAsync(User, "ai.generate", "AiArtifact", view.Id.ToString(),
                    $"AI soạn nháp lời giải phương án câu #{questionId}; model {view.Model}; chi phí {view.CostUsd} USD");
            return Ok(ApiResponse<AiArtifactView>.Ok(view));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("questions/{questionId:int}/ai/option-explanations")]
    public async Task<IActionResult> LatestDraft(int questionId)
    {
        try { return Ok(ApiResponse<AiArtifactView?>.Ok(await _store.LatestDraftAsync(questionId))); }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("ai/artifacts/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] AiExplanationsRequest? request)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var questionId = await _store.ApproveAsync(id, request, me.Value);
            await _audit.WriteAsync(User, "ai.approve", "AiArtifact", id.ToString(),
                $"Duyệt nháp AI cho câu #{questionId}; {request?.Items?.Count ?? 0} phương án");
            return Ok(ApiResponse<IReadOnlyList<AnswerExplanationView>>.Ok(await _store.GetExplanationsAsync(questionId), "Đã duyệt lời giải"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPost("ai/artifacts/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var questionId = await _store.RejectAsync(id, me.Value);
            await _audit.WriteAsync(User, "ai.reject", "AiArtifact", id.ToString(), $"Bỏ nháp AI của câu #{questionId}");
            return Ok(ApiResponse<string>.Ok("rejected", "Đã bỏ nháp"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("questions/{questionId:int}/explanations")]
    public async Task<IActionResult> GetExplanations(int questionId)
    {
        try { return Ok(ApiResponse<IReadOnlyList<AnswerExplanationView>>.Ok(await _store.GetExplanationsAsync(questionId))); }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpPut("questions/{questionId:int}/explanations")]
    public async Task<IActionResult> SetExplanations(int questionId, [FromBody] AiExplanationsRequest? request)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var result = await _store.SetExplanationsAsync(questionId, request, me.Value);
            await _audit.WriteAsync(User, "question.explanations", "Question", questionId.ToString(),
                $"Sửa lời giải phương án câu #{questionId}; {request?.Items?.Count ?? 0} phương án");
            return Ok(ApiResponse<IReadOnlyList<AnswerExplanationView>>.Ok(result, "Đã lưu lời giải phương án"));
        }
        catch (AiRequestException e) { return Error(e); }
    }

    [HttpGet("ai/usage")]
    [Authorize(Policy = "AdminManagement")]
    public async Task<IActionResult> Usage() => Ok(ApiResponse<object>.Ok(await _store.UsageAsync()));
}
