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

    public async Task<AiCallResult<IReadOnlyList<AiOptionExplanation>>> GenerateOptionExplanationsAsync(OptionExplanationRequest request,
        CancellationToken ct = default)
    {
        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxOutputTokens,
            System = AiPrompts.OptionExplanationSystem,
            Messages = [new BetaUserMessageParam { Content = AiPrompts.OptionExplanationUser(request) }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = _options.Effort switch { "low" => Effort.Low, "high" => Effort.High, _ => Effort.Medium },
                Format = new BetaJsonOutputFormat
                {
                    Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(AiPrompts.OptionExplanationSchema)!
                }
            },
        };
        if (_options.UseServerFallback)
            parameters = parameters with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };

        BetaMessage response;
        try { response = await _client.Beta.Messages.Create(parameters, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiGatewayException("AI_TIMEOUT"); }
        catch (AnthropicRateLimitException) { throw new AiGatewayException("AI_UPSTREAM", "rate limited"); }
        catch (AnthropicApiException e) { throw new AiGatewayException("AI_UPSTREAM", e.GetType().Name); }
        catch (HttpRequestException) { throw new AiGatewayException("AI_UPSTREAM", "network"); }
        catch (Exception e) when (e is not OperationCanceledException and not AiGatewayException)
        { throw new AiGatewayException("AI_UPSTREAM", e.GetType().Name); }   // lỗi IO/dữ liệu khác của SDK → 502 thay vì 500

        var stop = response.StopReason?.Raw();
        if (stop == "refusal") throw new AiGatewayException("AI_REFUSED");
        if (stop == "max_tokens") throw new AiGatewayException("AI_TRUNCATED");
        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text));
        var items = AiOutput.ParseOptionExplanations(text, request.Options.Select(x => x.AnswerId).ToList());
        var usage = response.Usage;
        return new AiCallResult<IReadOnlyList<AiOptionExplanation>>(items, response.Model?.Raw() ?? _options.Model,
            (int)usage.InputTokens, (int)usage.OutputTokens, (int)(usage.CacheReadInputTokens ?? 0));
    }
}
