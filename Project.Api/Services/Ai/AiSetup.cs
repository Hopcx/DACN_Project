using Project.Application.Services;

namespace Project.Api.Services.Ai;

/// <summary>To-be T27: dựng <see cref="AiRuntime"/> từ cấu hình "Ai" (kiểm khi khởi động). Không in khóa ra log.</summary>
public static class AiSetup
{
    public const string ApiKeyName = "ANTHROPIC_API_KEY";

    public static AiRuntime Create(IConfiguration configuration, IHostEnvironment environment)
    {
        var options = (configuration.GetSection("Ai").Get<AiOptions>() ?? new AiOptions()).Validate();
        if (!options.Enabled) return new AiRuntime(options, null);
        if (options.Provider == "fake")
        {
            if (!environment.IsDevelopment())
                throw new InvalidOperationException("Ai:Provider = fake chỉ được dùng ở môi trường Development.");
            return new AiRuntime(options, new FakeAiGateway());
        }
        var key = configuration[ApiKeyName];
        // Thiếu khóa → AI tắt (API trả AI_DISABLED, FE ẩn nút), ứng dụng vẫn chạy bình thường
        return string.IsNullOrWhiteSpace(key) ? new AiRuntime(options, null) : new AiRuntime(options, new AnthropicAiGateway(options, key.Trim()));
    }
}
