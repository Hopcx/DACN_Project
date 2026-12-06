using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Application.Common;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T24 (Q24-1/2/3/9 a): danh mục "hiểu sai" theo môn và liên kết phương án sai → hiểu sai. Quyền như ngân hàng câu
/// (QuestionManagement; Admin có toàn quyền). Liên kết sửa được cả với câu đã dùng trong đề (không đổi điểm), có audit.
/// </summary>
[ApiController]
[Authorize(Policy = "QuestionManagement")]
[DeadlockAsConflict]   // Review T24 #1: SetLinksAsync dùng Serializable
[Route("web")]
public class MisconceptionController : ControllerBase
{
    private readonly MisconceptionStore _store;
    private readonly BestEffortAudit _audit;
    public MisconceptionController(MisconceptionStore store, BestEffortAudit audit) { _store = store; _audit = audit; }

    [HttpGet("misconceptions")]
    public async Task<IActionResult> List([FromQuery] int subjectId, [FromQuery] int? chapterId, [FromQuery] string? textSearch,
        [FromQuery] bool includeHidden = false)
    {
        if (subjectId <= 0) return BadRequest(ApiResponse<string>.Fail("Thiếu môn học."));
        return Ok(ApiResponse<List<MisconceptionView>>.Ok(await _store.ListAsync(subjectId, chapterId, textSearch, includeHidden)));
    }

    [HttpPost("misconceptions")]
    public async Task<IActionResult> Create([FromBody] MisconceptionRequest request)
    {
        var result = await _store.CreateAsync(request, Actor());
        await _audit.WriteAsync(User, "misconception.create", "Misconception", result.Id.ToString(), $"Tạo hiểu sai #{result.Id} (môn #{result.SubjectId})");
        return Created("", ApiResponse<MisconceptionView>.Ok(result, "Đã tạo hiểu sai"));
    }

    [HttpPut("misconceptions/{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] MisconceptionRequest request)
    {
        var result = await _store.UpdateAsync(id, request, Actor());
        if (result == null) return NotFound(ApiResponse<string>.Fail("Hiểu sai không tồn tại"));
        await _audit.WriteAsync(User, "misconception.update", "Misconception", id.ToString(), $"Sửa hiểu sai #{id}; trạng thái {result.Status}");
        return Ok(ApiResponse<MisconceptionView>.Ok(result, "Đã cập nhật hiểu sai"));
    }

    /// <summary>Chưa được dùng → xóa hẳn; đang được phương án/sổ lỗi dùng → ẩn (data = "deleted" | "hidden").</summary>
    [HttpDelete("misconceptions/{id:int}")]
    public async Task<IActionResult> Remove(int id)
    {
        var result = await _store.RemoveAsync(id, Actor());
        if (result == null) return NotFound(ApiResponse<string>.Fail("Hiểu sai không tồn tại hoặc đã bị ẩn"));
        await _audit.WriteAsync(User, result == "deleted" ? "misconception.delete" : "misconception.hide", "Misconception", id.ToString(),
            result == "deleted" ? $"Xóa hiểu sai #{id}" : $"Ẩn hiểu sai #{id} (đang được dùng)");
        return Ok(ApiResponse<string>.Ok(result, result == "deleted" ? "Đã xóa hiểu sai" : "Hiểu sai đang được dùng nên đã ẩn"));
    }

    [HttpGet("questions/{questionId:int}/answer-misconceptions")]
    public async Task<IActionResult> GetLinks(int questionId)
    {
        var result = await _store.GetLinksAsync(questionId);
        return result == null ? NotFound(ApiResponse<string>.Fail("Câu hỏi không tồn tại")) : Ok(ApiResponse<AnswerMisconceptionsView>.Ok(result));
    }

    [HttpPut("questions/{questionId:int}/answer-misconceptions")]
    public async Task<IActionResult> SetLinks(int questionId, [FromBody] AnswerMisconceptionsRequest request)
    {
        var result = await _store.SetLinksAsync(questionId, request, Actor());
        if (result == null) return NotFound(ApiResponse<string>.Fail("Câu hỏi không tồn tại"));
        var (view, added, removed) = result.Value;
        if (added + removed > 0)
            await _audit.WriteAsync(User, "question.misconceptions", "Question", questionId.ToString(),
                $"Sửa hiểu sai theo phương án của câu #{questionId}: +{added} / −{removed}{(view.UsedInExam ? " (câu đã dùng trong đề)" : "")}");
        return Ok(ApiResponse<AnswerMisconceptionsView>.Ok(view, "Đã lưu hiểu sai theo phương án"));
    }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
