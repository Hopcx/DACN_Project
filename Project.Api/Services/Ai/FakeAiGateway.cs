using Project.Application.Services;

namespace Project.Api.Services.Ai;

/// <summary>
/// To-be T27 (Q27-10 a): gateway giả cho test/UAT — chỉ được bật ở môi trường Development (Ai:Provider = fake). Không gọi mạng,
/// không tốn tiền. Kết quả xác định; nội dung câu chứa "[ai-refuse]" → AI_REFUSED, "[ai-bad]" → AI_BAD_OUTPUT (để kiểm luồng lỗi).
/// Token cố định 1000 vào / 500 ra để kiểm ghi chi phí.
/// </summary>
public sealed class FakeAiGateway : IAiGateway
{
    public const string ModelName = "fake-model";
    private int _calls;
    public int Calls => _calls;

    public Task<AiCallResult<IReadOnlyList<AiOptionExplanation>>> GenerateOptionExplanationsAsync(OptionExplanationRequest request,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        if (request.Content.Contains("[ai-refuse]", StringComparison.Ordinal)) throw new AiGatewayException("AI_REFUSED");
        var json = request.Content.Contains("[ai-bad]", StringComparison.Ordinal)
            ? "{\"options\":[{\"answerId\":-1,\"explanation\":\"x\"}]}"
            : AiOutputJson(request);
        var items = AiOutput.ParseOptionExplanations(json, request.Options.Select(x => x.AnswerId).ToList());
        return Task.FromResult(new AiCallResult<IReadOnlyList<AiOptionExplanation>>(items, ModelName, 1000, 500, 0));
    }

    private static string AiOutputJson(OptionExplanationRequest request) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            options = request.Options.Select(o => new
            {
                answerId = o.AnswerId,
                explanation = $"[Thử nghiệm] Phương án \"{Short(o.Content)}\" {(o.IsCorrect ? "đúng" : "sai")} theo đáp án của giảng viên."
            })
        });

    /// <summary>
    /// To-be T28: gia sư giả — "[ai-refuse]" → AI_REFUSED (đã tính 800 vào / 20 ra), "[ai-bad]" → AI_BAD_OUTPUT (800 / 400);
    /// thành công 800 vào / 400 ra.
    /// </summary>
    public Task<AiCallResult<TutorHint>> GenerateTutorHintAsync(TutorHintRequest request, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        if (request.Content.Contains("[ai-refuse]", StringComparison.Ordinal))
            throw new AiGatewayException("AI_REFUSED", usage: new AiCallUsage(ModelName, 800, 20, 0));
        var selected = request.Options.Where(x => x.Selected).Select(x => Short(x.Content)).ToList();
        var chosen = selected.Count == 0 ? "không chọn phương án nào" : "chọn \"" + string.Join("\", \"", selected) + "\"";
        var json = request.Content.Contains("[ai-bad]", StringComparison.Ordinal)
            ? "{\"hint\":\"\",\"misconception\":\"\",\"explanation\":\"\",\"selfCheck\":\"\"}"
            : System.Text.Json.JsonSerializer.Serialize(new
            {
                hint = $"[Thử nghiệm] Nấc 1: bạn đã {chosen}. Hãy đọc lại yêu cầu của câu hỏi.",
                misconception = "[Thử nghiệm] Nấc 2: " + (request.Options.FirstOrDefault(x => x.Selected && x.Misconception != null)?.Misconception
                    ?? "có thể bạn đã nhầm khái niệm chính của câu."),
                explanation = "[Thử nghiệm] Nấc 3: đáp án đúng là " + string.Join(", ", request.Options.Where(x => x.IsCorrect).Select(x => Short(x.Content))) + ".",
                selfCheck = "[Thử nghiệm] Tự kiểm tra: bạn sẽ giải thích lại câu này thế nào?"
            });
        TutorHint hint;
        try { hint = AiTutorOutput.Parse(json); }
        catch (AiGatewayException e) { throw new AiGatewayException(e.Code, usage: new AiCallUsage(ModelName, 800, 400, 0)); }
        return Task.FromResult(new AiCallResult<TutorHint>(hint, ModelName, 800, 400, 0));
    }

    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "…";
}
