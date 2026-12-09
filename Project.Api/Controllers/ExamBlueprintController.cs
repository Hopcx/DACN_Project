using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Application.Common;
using Project.Application.DTOs.ExamDetailDTO;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T29: ma trận đề chương × mức độ của bài thi (Q29-2/3 a), lưới câu khả dụng, xem trước bộ chọn câu (không ghi) và tạo nhiều
/// mã đề một lần (Q29-7/8 a). Quyền như quản lý bài thi (Q29-13 a). Lỗi trả thông điệp có tiền tố mã: BLUEPRINT_* / EXAM_NOT_FOUND.
/// </summary>
[ApiController]
[Authorize(Policy = "ExamManagement")]
[DeadlockAsConflict]
[Route("web/exams/{examId:int}/blueprint")]
public class ExamBlueprintController : ControllerBase
{
    private readonly ExamBlueprintService _service;
    private readonly BestEffortAudit _audit;
    public ExamBlueprintController(ExamBlueprintService service, BestEffortAudit audit) { _service = service; _audit = audit; }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private ObjectResult Error(BlueprintException e) => StatusCode(e.Status, ApiResponse<string>.Fail(e.Message));

    [HttpGet]
    public async Task<IActionResult> Get(int examId)
    {
        try { return Ok(ApiResponse<BlueprintView>.Ok(await _service.GetAsync(examId))); }
        catch (BlueprintException e) { return Error(e); }
    }

    [HttpPut]
    public async Task<IActionResult> Save(int examId, [FromBody] BlueprintSaveRequest? request)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var view = await _service.SaveAsync(examId, request, me.Value);
            await _audit.WriteAsync(User, "exam.blueprint", "Exam", examId.ToString(),
                $"Lưu ma trận đề bài thi #{examId}: {view.Cells.Count} ô, {view.VariantCount} mã đề");
            return Ok(ApiResponse<BlueprintView>.Ok(view, "Đã lưu ma trận đề"));
        }
        catch (BlueprintException e) { return Error(e); }
    }

    [HttpGet("cells")]
    public async Task<IActionResult> Cells(int examId, [FromQuery] int? exposureDays, CancellationToken ct)
    {
        try { return Ok(ApiResponse<BlueprintCellsView>.Ok(await _service.CellsAsync(examId, exposureDays, ct))); }
        catch (BlueprintException e) { return Error(e); }
    }

    public sealed record PreviewRequest(int? Seed);

    [HttpPost("preview")]
    public async Task<IActionResult> Preview(int examId, [FromBody] PreviewRequest? request, CancellationToken ct)
    {
        try { return Ok(ApiResponse<BlueprintPreviewView>.Ok(await _service.PreviewAsync(examId, request?.Seed, ct))); }
        catch (BlueprintException e) { return Error(e); }
    }

    [HttpPost("variants")]
    public async Task<IActionResult> CreateVariants(int examId, [FromBody] BlueprintCreateRequest? request)
    {
        var me = Actor(); if (me == null) return Unauthorized();
        try
        {
            var result = await _service.CreateVariantsAsync(examId, request, me.Value);
            await _audit.WriteAsync(User, "exam.blueprint.variants", "Exam", examId.ToString(),
                $"Tạo {result.Count} mã đề từ ma trận cho bài thi #{examId}: {string.Join(", ", result.Select(x => x.Code))}");
            return Ok(ApiResponse<IReadOnlyList<ExamVariantResponseDto>>.Ok(result, $"Đã tạo {result.Count} mã đề"));
        }
        catch (BlueprintException e) { return Error(e); }
    }
}
