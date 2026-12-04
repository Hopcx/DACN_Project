using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Project.Api.Services;
using Project.Application.Common;

namespace Project.Api.Controllers;

/// <summary>
/// To-be T22 (Q22-4): thống kê chất lượng của một câu trong ngân hàng, trên mọi lượt thi đã chốt và chưa hủy chứa câu
/// (tối đa <see cref="ItemAnalysisQuery.MaxAttemptsPerQuestion"/> lượt gần nhất). Quyền như quản lý câu hỏi. Không trả đáp án đúng.
/// </summary>
[ApiController]
[Authorize(Policy = "QuestionManagement")]
[Route("web/questions")]
public sealed class QuestionStatisticsController : ControllerBase
{
    private readonly ItemAnalysisQuery _items;
    public QuestionStatisticsController(ItemAnalysisQuery items) => _items = items;

    [HttpGet("{id:int}/statistics")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var view = await _items.LoadQuestionAsync(id, ct);
        if (view == null) return NotFound(ApiResponse<string>.Fail("Question không tồn tại"));
        // Một câu: trả thẳng số liệu của câu (null khi chưa có lượt thi nào)
        return Ok(ApiResponse<object>.Ok(new
        {
            questionId = id, view.ComputedAtUtc, view.AttemptCount, view.ScheduleCount, thresholds = view.Thresholds,
            item = view.Items.FirstOrDefault()
        }));
    }
}
