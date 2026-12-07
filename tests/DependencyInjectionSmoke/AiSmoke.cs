using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Project.Api.Services.Ai;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Domain.ValueObjects;

/// <summary>
/// T27: quy tắc AI — cấu hình, mã băm đầu vào (cache), chi phí, đọc đầu ra không tin cậy, snapshot v9 (lời giải phương án),
/// điều kiện hiện lời giải cho học viên, gateway giả và cách dựng AiRuntime (tắt / thiếu khóa / fake ngoài Development). Không SQL/API/mạng.
/// </summary>
internal static class AiSmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("AI: " + message); }

    private static void Throws<T>(Action action, string message, Func<T, bool>? when = null) where T : Exception
    {
        try { action(); }
        catch (T e) when (when == null || when(e)) { return; }
        throw new Exception("AI: " + message);
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "smoke";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();

    public static void Run()
    {
        // ---- Cấu hình
        var o = new AiOptions().Validate();
        Check(!o.Enabled && o.Model == "claude-opus-5-5" && o.Effort == "medium" && o.MonthlyBudgetUsd == 5 && o.PerUserDailyLimit == 50,
            "Defaults: disabled, claude-opus-5-5, medium, $5/month, 50/day.");
        Throws<InvalidOperationException>(() => new AiOptions { Provider = "openai" }.Validate(), "Unknown provider rejected.");
        Throws<InvalidOperationException>(() => new AiOptions { Effort = "max" }.Validate(), "Effort outside low/medium/high rejected.");
        Throws<InvalidOperationException>(() => new AiOptions { MaxOutputTokens = 10 }.Validate(), "Tiny max tokens rejected.");
        Throws<InvalidOperationException>(() => new AiOptions { MonthlyBudgetUsd = -1 }.Validate(), "Negative budget rejected.");

        // ---- Chi phí: tokens × USD/1M token = micro-USD
        Check(AiCost.MicroUsd(o, 1000, 500, 0) == 14_000 && AiCost.Usd(14_000) == 0.014m, "1000 in × $4 + 500 out × $20 = $0.014.");
        Check(AiCost.MicroUsd(o, 0, 0, 1_000_000) == 200_000, "Cache reads priced at $0.2/M.");
        Check(AiCost.MicroUsd(o, -5, -5, -5) == 0, "Negative token counts never produce negative cost.");
        Check(AiCost.BudgetMicroUsd(o) == 5_000_000, "Budget $5 = 5,000,000 micro-USD.");

        // ---- Mã băm đầu vào: ổn định, không phụ thuộc thứ tự phương án, đổi khi nội dung/model/prompt đổi
        AiOptionInput Opt(int id, string c, bool ok, string? m = null) => new(id, c, ok, m);
        var request = new OptionExplanationRequest(7, 2, "Toán", "Chương 1", "1 + 1 = ?", null, [Opt(1, "2", true), Opt(2, "3", false, "Cộng nhầm")]);
        var reordered = request with { Options = [request.Options[1], request.Options[0]] };
        var h = AiInputHash.Of(request, "m", "v1");
        Check(h.Length == 64 && h == AiInputHash.Of(reordered, "m", "v1"), "Hash stable and independent of option order.");
        Check(h != AiInputHash.Of(request with { Content = "1 + 2 = ?" }, "m", "v1"), "Hash changes with content.");
        Check(h != AiInputHash.Of(request, "m2", "v1") && h != AiInputHash.Of(request, "m", "v2"), "Hash changes with model / prompt version.");
        Check(h != AiInputHash.Of(request with { Options = [Opt(1, "2", false), Opt(2, "3", true, "Cộng nhầm")] }, "m", "v1"), "Hash changes with answer key.");
        var user = AiPrompts.OptionExplanationUser(request);
        Check(user.StartsWith("<cau_hoi>") && user.Contains("Cộng nhầm") && user.Contains("\"answerId\":1") && !user.Contains("\\u"),
            "User prompt wraps unescaped Vietnamese JSON data in a tag.");
        Check(JsonDocument.Parse(AiPrompts.OptionExplanationSchema).RootElement.GetProperty("required")[0].GetString() == "options", "Schema is valid JSON.");

        // ---- Đầu ra AI không tin cậy
        IReadOnlyCollection<int> ids = [1, 2];
        var parsed = AiOutput.ParseOptionExplanations(
            "{\"options\":[{\"answerId\":2,\"explanation\":\"  sai vì cộng nhầm \"},{\"answerId\":99,\"explanation\":\"lạ\"}," +
            "{\"answerId\":2,\"explanation\":\"trùng\"},{\"answerId\":1,\"explanation\":\"\"},{\"answerId\":\"x\",\"explanation\":\"kiểu sai\"}]}", ids);
        Check(parsed.Count == 1 && parsed[0].AnswerId == 2 && parsed[0].Explanation == "sai vì cộng nhầm",
            "Unknown, duplicate, empty and wrongly typed items dropped; text trimmed.");
        var longText = new string('a', 2500);
        var cut = AiOutput.ParseOptionExplanations($"{{\"options\":[{{\"answerId\":1,\"explanation\":\"{longText}\"}}]}}", ids);
        Check(cut[0].Explanation.Length == 2000 && cut[0].Explanation.EndsWith('…'), "Over-long explanation cut to 2000 chars with ellipsis.");
        foreach (var bad in new[] { null, "", "không phải json", "[]", "{\"options\":{}}", "{\"options\":[{\"answerId\":5,\"explanation\":\"x\"}]}" })
            Throws<AiGatewayException>(() => AiOutput.ParseOptionExplanations(bad, ids), $"Bad output rejected: {bad}", e => e.Code == "AI_BAD_OUTPUT");
        var roundTrip = AiOutput.Deserialize(AiOutput.Serialize(parsed));
        Check(roundTrip.Count == 1 && roundTrip[0] == parsed[0] && !AiOutput.Serialize(parsed).Contains("\\u"), "Content JSON round-trips (unescaped).");

        // ---- Lời giải phương án: chuẩn hóa + snapshot v9 chỉ cho loại 1–3
        Check(OptionExplanations.TryNormalize("  x ", out var n1) && n1 == "x" && OptionExplanations.TryNormalize("   ", out var n2) && n2 == null,
            "Normalize trims; blank → null.");
        Check(!OptionExplanations.TryNormalize(new string('b', 2001), out _), "Over 2000 chars rejected.");
        var q = new Question { Id = 1, SubjectId = 1, Status = 1, QuestionTypeId = 2, Content = "Q" };
        q.Answers.Add(new Answer { Id = 11, QuestionId = 1, Status = 1, Content = "A", IsCorrect = true, Explanation = "  vì A đúng " });
        q.Answers.Add(new Answer { Id = 12, QuestionId = 1, Status = 1, Content = "B", IsCorrect = false, Explanation = "vì B sai" });
        q.Answers.Add(new Answer { Id = 13, QuestionId = 1, Status = 1, Content = "C", IsCorrect = false, Explanation = "   " });
        var built = AttemptSnapshotFactory.BuildQuestion(q, 1);
        Check(built.Options[0].Explanation == "vì A đúng" && built.Options[1].Explanation == "vì B sai" && built.Options[2].Explanation == null,
            "Snapshot captures trimmed per-option explanations (blank → null).");
        var statements = new Question { Id = 2, SubjectId = 1, Status = 1, QuestionTypeId = 6, Content = "S" };
        statements.Answers.Add(new Answer { Id = 21, Status = 1, Content = "m1", IsCorrect = true, Explanation = "không được chụp" });
        statements.Answers.Add(new Answer { Id = 22, Status = 1, Content = "m2", IsCorrect = false });
        Check(AttemptSnapshotFactory.BuildQuestion(statements, 1).Options.All(x => x.Explanation == null), "Types 4–6 never carry option explanations.");
        var v8 = JsonSerializer.Deserialize<AttemptOptionSnapshot>("{\"Id\":\"" + Guid.NewGuid() + "\",\"SourceAnswerId\":1,\"Content\":\"A\",\"IsCorrect\":true}")!;
        Check(v8.Explanation == null, "v8 option JSON (no explanation) still deserializes.");

        // ---- Học viên thấy: phương án đúng + phương án sai đã chọn
        var picked = new HashSet<Guid> { built.Options[1].Id };
        Check(OptionExplanations.Visible(built, built.Options[0], picked) == "vì A đúng", "Correct option explanation visible.");
        Check(OptionExplanations.Visible(built, built.Options[1], picked) == "vì B sai", "Chosen wrong option explanation visible.");
        var notPicked = new HashSet<Guid>();
        Check(OptionExplanations.Visible(built, built.Options[1], notPicked) == null, "Unchosen wrong option explanation hidden.");
        var list = OptionExplanations.VisibleList(built, picked);
        Check(list.Count == 2 && list[0].OptionId == built.Options[0].Id, "Visible list = correct + chosen wrong.");
        var check = PracticeCheck.Result(built, new AttemptAnswerDto(built.Id, [built.Options[1].Id]));
        Check(check.OptionExplanations!.Count == 2 && !check.IsCorrect, "Practice check result carries visible option explanations.");

        // ---- Gateway giả
        var fake = new FakeAiGateway();
        var result = fake.GenerateOptionExplanationsAsync(request).GetAwaiter().GetResult();
        Check(result.Value.Count == 2 && result.Model == FakeAiGateway.ModelName && result.InputTokens == 1000 && result.OutputTokens == 500 &&
            result.Value.Single(x => x.AnswerId == 2).Explanation.Contains("sai"), "Fake gateway: deterministic, marks right/wrong, fixed tokens.");
        Throws<AiGatewayException>(() => fake.GenerateOptionExplanationsAsync(request with { Content = "x [ai-refuse]" }).GetAwaiter().GetResult(),
            "Fake refusal trigger.", e => e.Code == "AI_REFUSED");
        Throws<AiGatewayException>(() => fake.GenerateOptionExplanationsAsync(request with { Content = "x [ai-bad]" }).GetAwaiter().GetResult(),
            "Fake bad-output trigger.", e => e.Code == "AI_BAD_OUTPUT");

        // ---- Dựng AiRuntime
        Check(!AiSetup.Create(Config(), new Env("Development")).Enabled, "No config → AI disabled.");
        Check(!AiSetup.Create(Config(("Ai:Enabled", "true")), new Env("Production")).Enabled, "Enabled without key → disabled (no crash).");
        var withKey = AiSetup.Create(Config(("Ai:Enabled", "true"), ("ANTHROPIC_API_KEY", "sk-test-not-real")), new Env("Production"));
        Check(withKey.Enabled && withKey.Gateway is AnthropicAiGateway, "Enabled + key → Anthropic gateway (no network call at startup).");
        Check(AiSetup.Create(Config(("Ai:Enabled", "true"), ("Ai:Provider", "fake")), new Env("Development")).Gateway is FakeAiGateway,
            "Fake provider allowed in Development.");
        Throws<InvalidOperationException>(() => AiSetup.Create(Config(("Ai:Enabled", "true"), ("Ai:Provider", "fake")), new Env("Production")),
            "Fake provider refused outside Development.");
        Check(!AiSetup.Create(Config(("Ai:Enabled", "false"), ("ANTHROPIC_API_KEY", "sk-test-not-real")), new Env("Production")).Enabled,
            "Key alone does not enable AI.");
        Console.WriteLine("AI_RULES_SNAPSHOT_V9_SETUP=PASS (isolated; no SQL/API/network)");
    }
}
