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

    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "…";
}
