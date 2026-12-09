using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Project.Application.Services;

namespace Project.Api.Services.Ai;

/// <summary>
/// To-be T27 (Q27-2 a): gọi Claude qua SDK C# chính thức (NuGet Anthropic). Structured output theo JSON Schema; fallback phía server
/// khi model từ chối (nếu bật); refusal / max_tokens / lỗi mạng → <see cref="AiGatewayException"/> có mã, không lưu nháp hỏng.
/// Khóa API do người gọi truyền vào (đọc từ cấu hình ANTHROPIC_API_KEY) — không ghi log.
/// To-be T28: gia sư AI dùng cùng client với model / effort / số token riêng (Ai:Tutor).
/// </summary>
public sealed class AnthropicAiGateway : IAiGateway
{
    private readonly AnthropicClient _client;
    private readonly AiOptions _options;

    public AnthropicAiGateway(AiOptions options, string apiKey)
    {
        _options = options;
        // Review N4: không tự thử lại — một lần gọi ≤ TimeoutSeconds, nằm trong thời gian chờ của FE (120 giây)
        _client = new AnthropicClient { ApiKey = apiKey, Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds), MaxRetries = 0 };
    }

    private sealed record Call(string Model, string Effort, int MaxTokens, bool Fallback, string System, string User, string Schema);

    private async Task<(string Text, string Model, int Input, int Output, int CacheRead)> SendAsync(Call call, CancellationToken ct)
    {
        var parameters = new MessageCreateParams
        {
            Model = call.Model,
            MaxTokens = call.MaxTokens,
            System = call.System,
            Messages = [new BetaUserMessageParam { Content = call.User }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = call.Effort switch { "low" => Effort.Low, "high" => Effort.High, _ => Effort.Medium },
                Format = new BetaJsonOutputFormat
                {
                    Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(call.Schema)!
                }
            },
        };
        if (call.Fallback)
            parameters = parameters with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };

        BetaMessage response;
        try { response = await _client.Beta.Messages.Create(parameters, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiGatewayException("AI_TIMEOUT"); }
        catch (AnthropicRateLimitException) { throw new AiGatewayException("AI_UPSTREAM", "rate limited"); }
        catch (AnthropicApiException e) { throw new AiGatewayException("AI_UPSTREAM", e.GetType().Name); }
        catch (HttpRequestException) { throw new AiGatewayException("AI_UPSTREAM", "network"); }
        catch (Exception e) when (e is not OperationCanceledException and not AiGatewayException)
        { throw new AiGatewayException("AI_UPSTREAM", e.GetType().Name); }   // lỗi IO/dữ liệu khác của SDK → 502 thay vì 500

        var usage = response.Usage;
        var billed = new AiCallUsage(response.Model?.Raw() ?? call.Model, (int)usage.InputTokens, (int)usage.OutputTokens,
            (int)(usage.CacheReadInputTokens ?? 0));
        var stop = response.StopReason?.Raw();
        // Review T28 R1: đã tính tiền → lỗi mang theo token để người gọi ghi chi phí
        if (stop == "refusal") throw new AiGatewayException("AI_REFUSED", usage: billed);
        if (stop == "max_tokens") throw new AiGatewayException("AI_TRUNCATED", usage: billed);
        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text));
        return (text, billed.Model, billed.InputTokens, billed.OutputTokens, billed.CacheReadTokens);
    }

    /// <summary>Phân tích đầu ra; sai khuôn → AI_BAD_OUTPUT kèm token đã tính tiền.</summary>
    private static T ParseBilled<T>(Func<T> parse, string model, int input, int output, int cacheRead)
    {
        try { return parse(); }
        catch (AiGatewayException e) when (e.Usage == null)
        { throw new AiGatewayException(e.Code, e.Message, new AiCallUsage(model, input, output, cacheRead)); }
    }

    public async Task<AiCallResult<IReadOnlyList<AiOptionExplanation>>> GenerateOptionExplanationsAsync(OptionExplanationRequest request,
        CancellationToken ct = default)
    {
        var r = await SendAsync(new Call(_options.Model, _options.Effort, _options.MaxOutputTokens, _options.UseServerFallback,
            AiPrompts.OptionExplanationSystem, AiPrompts.OptionExplanationUser(request), AiPrompts.OptionExplanationSchema), ct);
        var items = ParseBilled(() => AiOutput.ParseOptionExplanations(r.Text, request.Options.Select(x => x.AnswerId).ToList()),
            r.Model, r.Input, r.Output, r.CacheRead);
        return new AiCallResult<IReadOnlyList<AiOptionExplanation>>(items, r.Model, r.Input, r.Output, r.CacheRead);
    }

    /// <summary>To-be T29 (Q29-12 a): cùng model/effort/ngân sách như T27, số token đầu ra riêng.</summary>
    public async Task<AiCallResult<IReadOnlyList<AiDraftQuestion>>> GenerateQuestionDraftsAsync(QuestionDraftRequest request, CancellationToken ct = default)
    {
        var r = await SendAsync(new Call(_options.Model, _options.Effort, _options.QuestionDraftMaxOutputTokens, _options.UseServerFallback,
            AiQuestionDraftPrompts.System, AiQuestionDraftPrompts.User(request), AiQuestionDraftPrompts.Schema), ct);
        var items = ParseBilled(() => AiQuestionDraftOutput.Parse(r.Text, request), r.Model, r.Input, r.Output, r.CacheRead);
        return new AiCallResult<IReadOnlyList<AiDraftQuestion>>(items, r.Model, r.Input, r.Output, r.CacheRead);
    }

    public async Task<AiCallResult<TutorHint>> GenerateTutorHintAsync(TutorHintRequest request, CancellationToken ct = default)
    {
        var t = _options.Tutor;
        var r = await SendAsync(new Call(t.Model, t.Effort, t.MaxOutputTokens, t.UseServerFallback,
            AiTutorPrompts.System, AiTutorPrompts.User(request), AiTutorPrompts.Schema), ct);
        var hint = ParseBilled(() => AiTutorOutput.Parse(r.Text), r.Model, r.Input, r.Output, r.CacheRead);
        return new AiCallResult<TutorHint>(hint, r.Model, r.Input, r.Output, r.CacheRead);
    }
}
