using System.Collections.Concurrent;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services.Ai;

/// <summary>Trạng thái AI lúc chạy: cấu hình đã kiểm + gateway (null = AI tắt).</summary>
public sealed class AiRuntime
{
    public AiOptions Options { get; }
    public IAiGateway? Gateway { get; }
    public bool Enabled => Gateway != null;
    public AiRuntime(AiOptions options, IAiGateway? gateway) { Options = options; Gateway = gateway; }
}

/// <summary>Lỗi nghiệp vụ AI có mã + HTTP status (controller trả nguyên).</summary>
public sealed class AiRequestException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public sealed record AiExplanationItem(int AnswerId, string? Explanation);
public sealed record AiExplanationsRequest(IReadOnlyList<AiExplanationItem>? Items);
public sealed record AiArtifactView(Guid Id, int QuestionId, string Status, string Model, string PromptVersion,
    IReadOnlyList<AiOptionExplanation> Items, decimal CostUsd, DateTime CreatedAtUtc, bool Cached);
public sealed record AiStatusView(bool Enabled, string? Model, int DailyLimit, int TodayUsed, bool BudgetExhausted,
    decimal? MonthlyBudgetUsd, decimal? MonthSpentUsd);
public sealed record AnswerExplanationView(int AnswerId, string Content, bool IsCorrect, string? Explanation);

/// <summary>
/// To-be T27: sinh nháp lời giải phương án bằng AI (có ngân sách tháng, hạn mức ngày, cache theo mã băm đầu vào), duyệt / bỏ nháp,
/// và sửa tay lời giải phương án. Chỉ câu loại 1–3 còn hiện. Nháp không đến học viên; duyệt mới ghi Answers.Explanation.
/// Ngân sách/hạn mức kiểm trước khi gọi (hai lần gọi đồng thời có thể vượt nhẹ một lượt — chấp nhận, ghi trong tài liệu).
/// </summary>
public sealed class AiExplanationStore
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> QuestionLocks = new();
    private readonly ProjectDACNDbContext _db;
    private readonly AiRuntime _ai;
    public AiExplanationStore(ProjectDACNDbContext db, AiRuntime ai) { _db = db; _ai = ai; }

    private static DateTime MonthStart(DateTime now) => new(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<long> MonthSpentMicroUsdAsync(DateTime now) =>
        await _db.AiArtifacts.Where(x => x.CreatedAtUtc >= MonthStart(now)).SumAsync(x => (long?)x.CostMicroUsd) ?? 0;

    private Task<int> TodayUsedAsync(Guid actor, DateTime now) => TeacherCallsTodayAsync(_db, actor, now);

    /// <summary>
    /// Lượt gọi AI của giảng viên trong ngày UTC (hạn mức Ai:PerUserDailyLimit chung): mỗi nháp lời giải phương án là một lượt;
    /// To-be T29 (Q29-12 a): mỗi lần soạn nháp câu (một BatchId, dù tạo nhiều câu) là một lượt.
    /// </summary>
    public static async Task<int> TeacherCallsTodayAsync(ProjectDACNDbContext db, Guid actor, DateTime now) =>
        await db.AiArtifacts.CountAsync(x => x.CreatedBy == actor && x.Kind == AiArtifact.KindOptionExplanation && x.CreatedAtUtc >= now.Date) +
        await db.AiArtifacts.Where(x => x.CreatedBy == actor && x.Kind == AiArtifact.KindQuestionDraft && x.CreatedAtUtc >= now.Date)
            .Select(x => x.BatchId).Distinct().CountAsync();

    public async Task<AiStatusView> StatusAsync(Guid actor, bool admin)
    {
        var now = DateTime.UtcNow;
        var o = _ai.Options;
        if (!_ai.Enabled) return new AiStatusView(false, null, 0, 0, false, null, null);
        var spent = await MonthSpentMicroUsdAsync(now);
        return new AiStatusView(true, o.Model, o.PerUserDailyLimit, await TodayUsedAsync(actor, now), spent >= AiCost.BudgetMicroUsd(o),
            admin ? o.MonthlyBudgetUsd : null, admin ? AiCost.Usd(spent) : null);
    }

    /// <summary>Câu + phương án đang hoạt động (Status 1), theo thứ tự Id. Không có / đã ẩn → 404; loại 4–6 → 400.</summary>
    private async Task<Question> LoadQuestionAsync(int questionId, bool tracking = false)
    {
        var query = _db.Questions.Include(x => x.Answers).AsQueryable();
        if (!tracking) query = query.AsNoTracking();
        var question = await query.FirstOrDefaultAsync(x => x.Id == questionId);
        if (question == null || question.Status == 255) throw new AiRequestException(404, "QUESTION_NOT_FOUND");
        if (!OptionExplanations.Supports(question.QuestionTypeId)) throw new AiRequestException(400, "AI_UNSUPPORTED_TYPE");
        return question;
    }

    private static List<Answer> Active(Question q) => q.Answers.Where(x => x.Status == 1).OrderBy(x => x.Id).ToList();

    private async Task<OptionExplanationRequest> BuildRequestAsync(Question q)
    {
        var answers = Active(q);
        if (answers.Count < 2) throw new AiRequestException(400, "AI_TOO_FEW_OPTIONS");
        var ids = answers.Select(x => x.Id).ToList();
        var misconceptions = await _db.AnswerMisconceptions.AsNoTracking()
            .Where(x => ids.Contains(x.AnswerId) && x.Misconception.Status == 1)
            .ToDictionaryAsync(x => x.AnswerId, x => x.Misconception.Name);
        var subject = await _db.Subjects.Where(x => x.Id == q.SubjectId).Select(x => x.Name).FirstOrDefaultAsync() ?? "";
        var chapter = q.ChapterId == null ? null : await _db.Chapters.Where(x => x.Id == q.ChapterId).Select(x => x.Name).FirstOrDefaultAsync();
        return new OptionExplanationRequest(q.Id, q.QuestionTypeId, subject, chapter, q.Content.Trim(),
            string.IsNullOrWhiteSpace(q.Explanation) ? null : q.Explanation.Trim(),
            answers.Select(a => new AiOptionInput(a.Id, a.Content.Trim(), a.IsCorrect,
                !a.IsCorrect ? misconceptions.GetValueOrDefault(a.Id) : null)).ToList());
    }

    private static AiArtifactView View(AiArtifact a, bool cached) =>
        new(a.Id, a.QuestionId!.Value, a.Status, a.Model, a.PromptVersion, AiOutput.Deserialize(a.ContentJson), AiCost.Usd(a.CostMicroUsd),
            DateTime.SpecifyKind(a.CreatedAtUtc, DateTimeKind.Utc), cached);

    /// <param name="allowCall">Chống bấm liên tục (review N5): chỉ hỏi khi sắp gọi AI thật — lượt trúng cache không bị tính.</param>
    public async Task<AiArtifactView> GenerateAsync(int questionId, Guid actor, CancellationToken ct, Func<bool>? allowCall = null)
    {
        if (!_ai.Enabled) throw new AiRequestException(503, "AI_DISABLED");
        var gate = QuestionLocks.GetOrAdd(questionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);   // một lần gọi mỗi câu trong tiến trình này: tránh trả tiền hai lần cho cùng một nháp
        try
        {
            var question = await LoadQuestionAsync(questionId);
            var request = await BuildRequestAsync(question);
            var o = _ai.Options;
            var hash = AiInputHash.Of(request, o.Model, AiPrompts.OptionExplanationVersion);
            // Cache (Q27-8 a): cùng đầu vào + model + phiên bản prompt và nháp còn chờ duyệt → trả lại, không gọi AI, không tính hạn mức.
            // Bản đã duyệt/bỏ không dùng lại (review R1): hash không gồm lời giải hiện có; trả bản đã duyệt sẽ khóa giảng viên ở 409.
            var hit = await _db.AiArtifacts.AsNoTracking()
                .Where(x => x.QuestionId == questionId && x.Kind == AiArtifact.KindOptionExplanation && x.InputHash == hash && x.Status == AiArtifact.StatusDraft)
                .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (hit != null) return View(hit, true);
            if (allowCall != null && !allowCall()) throw new AiRequestException(429, "AI_RATE_LIMITED");
            var now = DateTime.UtcNow;
            if (await MonthSpentMicroUsdAsync(now) >= AiCost.BudgetMicroUsd(o)) throw new AiRequestException(429, "AI_BUDGET_EXCEEDED");
            if (await TodayUsedAsync(actor, now) >= o.PerUserDailyLimit) throw new AiRequestException(429, "AI_DAILY_LIMIT");
            AiCallResult<IReadOnlyList<AiOptionExplanation>> result;
            try { result = await _ai.Gateway!.GenerateOptionExplanationsAsync(request, ct); }
            catch (AiGatewayException e) { throw new AiRequestException(e.Code is "AI_REFUSED" ? 422 : 502, e.Code); }
            var row = new AiArtifact
            {
                Id = Guid.NewGuid(), QuestionId = questionId, Status = AiArtifact.StatusDraft, Model = Trim(result.Model, 100),
                PromptVersion = AiPrompts.OptionExplanationVersion, InputHash = hash, ContentJson = AiOutput.Serialize(result.Value),
                InputTokens = result.InputTokens, OutputTokens = result.OutputTokens, CacheReadTokens = result.CacheReadTokens,
                CostMicroUsd = AiCost.MicroUsd(o, result.InputTokens, result.OutputTokens, result.CacheReadTokens),
                CreatedBy = actor, CreatedAtUtc = DateTime.UtcNow
            };
            _db.AiArtifacts.Add(row);
            await _db.SaveChangesAsync(CancellationToken.None);   // đã trả tiền → luôn ghi nguồn gốc/chi phí, kể cả khi client hủy
            return View(row, false);
        }
        finally { gate.Release(); }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Nháp mới nhất (chưa duyệt/bỏ) của câu — để mở lại khi quay lại trình soạn.</summary>
    public async Task<AiArtifactView?> LatestDraftAsync(int questionId)
    {
        await LoadQuestionAsync(questionId);
        var row = await _db.AiArtifacts.AsNoTracking().Where(x => x.QuestionId == questionId && x.Kind == AiArtifact.KindOptionExplanation && x.Status == AiArtifact.StatusDraft)
            .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync();
        return row == null ? null : View(row, false);
    }

    /// <summary>
    /// Kiểm và chuẩn hóa danh sách lời giải: answerId thuộc phương án đang hoạt động của câu, không trùng, ≤ 2000 ký tự (rỗng = xóa).
    /// </summary>
    private static List<(Answer Answer, string? Text)> Resolve(Question q, AiExplanationsRequest? request)
    {
        var items = request?.Items;
        if (items == null || items.Count == 0) throw new AiRequestException(400, "EXPLANATIONS_REQUIRED");
        var active = Active(q).ToDictionary(x => x.Id);
        if (items.Count > active.Count || items.Select(x => x.AnswerId).Distinct().Count() != items.Count)
            throw new AiRequestException(400, "EXPLANATIONS_INVALID");
        var result = new List<(Answer, string?)>();
        foreach (var item in items)
        {
            if (!active.TryGetValue(item.AnswerId, out var answer)) throw new AiRequestException(409, "EXPLANATIONS_STALE");
            if (!OptionExplanations.TryNormalize(item.Explanation, out var text)) throw new AiRequestException(400, "EXPLANATION_TOO_LONG");
            result.Add((answer, text));
        }
        return result;
    }

    /// <summary>Duyệt nháp (Q27 a): nội dung đã sửa ghi vào Answers.Explanation; nháp → approved. Phương án đã đổi (sửa câu) → 409.</summary>
    public async Task<int> ApproveAsync(Guid artifactId, AiExplanationsRequest? request, Guid actor)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var artifact = await _db.AiArtifacts.FromSqlInterpolated($"SELECT * FROM dbo.AiArtifacts WITH (UPDLOCK, ROWLOCK) WHERE Id = {artifactId}")
            .FirstOrDefaultAsync();
        if (artifact == null || artifact.Kind != AiArtifact.KindOptionExplanation) throw new AiRequestException(404, "AI_ARTIFACT_NOT_FOUND");
        if (artifact.Status != AiArtifact.StatusDraft) throw new AiRequestException(409, "AI_ARTIFACT_NOT_DRAFT");
        // Review N1: khóa câu như SetExplanationsAsync để không chen với PUT câu hỏi đang dựng lại đáp án
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Questions WITH (UPDLOCK, ROWLOCK) WHERE Id = {artifact.QuestionId}");
        var question = await LoadQuestionAsync(artifact.QuestionId!.Value, tracking: true);
        var draftIds = AiOutput.Deserialize(artifact.ContentJson).Select(x => x.AnswerId).ToHashSet();
        if (!draftIds.IsSubsetOf(Active(question).Select(x => x.Id))) throw new AiRequestException(409, "AI_ARTIFACT_STALE");
        var resolved = Resolve(question, request);
        foreach (var (answer, text) in resolved)
        {
            answer.Explanation = text;
            answer.UpdatedBy = actor; answer.UpdatedAt = DateTime.UtcNow;
        }
        artifact.Status = AiArtifact.StatusApproved;
        artifact.ReviewedBy = actor; artifact.ReviewedAtUtc = DateTime.UtcNow;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { throw new AiRequestException(409, "AI_ARTIFACT_STALE"); }
        await tx.CommitAsync();
        return artifact.QuestionId!.Value;
    }

    public async Task<int> RejectAsync(Guid artifactId, Guid actor)
    {
        var questionId = await _db.AiArtifacts.Where(x => x.Id == artifactId && x.Kind == AiArtifact.KindOptionExplanation)
            .Select(x => (int?)x.QuestionId).FirstOrDefaultAsync();
        if (questionId == null) throw new AiRequestException(404, "AI_ARTIFACT_NOT_FOUND");
        var now = DateTime.UtcNow;
        var changed = await _db.AiArtifacts.Where(x => x.Id == artifactId && x.Status == AiArtifact.StatusDraft)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AiArtifact.StatusRejected)
                .SetProperty(x => x.ReviewedBy, actor).SetProperty(x => x.ReviewedAtUtc, now));
        if (changed == 0) throw new AiRequestException(409, "AI_ARTIFACT_NOT_DRAFT");
        return questionId.Value;
    }

    public async Task<IReadOnlyList<AnswerExplanationView>> GetExplanationsAsync(int questionId)
    {
        var q = await LoadQuestionAsync(questionId);
        return Active(q).Select(a => new AnswerExplanationView(a.Id, a.Content, a.IsCorrect, a.Explanation)).ToList();
    }

    /// <summary>Sửa tay lời giải phương án (Q27-7 a) — được cả khi câu đã dùng trong đề (không đổi điểm; bài đã làm giữ snapshot).</summary>
    public async Task<IReadOnlyList<AnswerExplanationView>> SetExplanationsAsync(int questionId, AiExplanationsRequest? request, Guid actor)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Questions WITH (UPDLOCK, ROWLOCK) WHERE Id = {questionId}");
        var q = await LoadQuestionAsync(questionId, tracking: true);
        foreach (var (answer, text) in Resolve(q, request))
        {
            if (answer.Explanation == text) continue;
            answer.Explanation = text;
            answer.UpdatedBy = actor; answer.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return Active(q).Select(a => new AnswerExplanationView(a.Id, a.Content, a.IsCorrect, a.Explanation)).ToList();
    }

    public async Task<object> UsageAsync()
    {
        var now = DateTime.UtcNow;
        var start = MonthStart(now);
        var rows = await _db.AiArtifacts.AsNoTracking().Where(x => x.CreatedAtUtc >= start)
            .GroupBy(x => new { x.Model, x.Status, x.Kind })
            .Select(g => new { g.Key.Model, g.Key.Status, g.Key.Kind, Calls = g.Count(), Cost = g.Sum(x => x.CostMicroUsd),
                Input = g.Sum(x => (long)x.InputTokens), Output = g.Sum(x => (long)x.OutputTokens) })
            .ToListAsync();
        var spent = rows.Sum(x => x.Cost);
        // T29: nháp câu ghi mỗi câu một dòng — "lượt gọi" của loại này là số lần gọi (BatchId), không phải số dòng
        var draftUsage = await AiQuestionDraftService.UsageAsync(_db, start);
        var draftCallsByModel = await _db.AiArtifacts.AsNoTracking()
            .Where(x => x.Kind == AiArtifact.KindQuestionDraft && x.CreatedAtUtc >= start)
            .GroupBy(x => x.Model).Select(g => new { Model = g.Key, Calls = g.Select(x => x.BatchId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Model, x => x.Calls);
        int Calls(IEnumerable<int> nonDraftRows, int draftCalls) => nonDraftRows.Sum() + draftCalls;
        return new
        {
            month = start.ToString("yyyy-MM"), enabled = _ai.Enabled, model = _ai.Options.Model,
            budgetUsd = _ai.Options.MonthlyBudgetUsd, spentUsd = AiCost.Usd(spent),
            calls = Calls(rows.Where(x => x.Kind != AiArtifact.KindQuestionDraft).Select(x => x.Calls), draftUsage.Calls),
            // T27: đếm nháp lời giải phương án; T28: gia sư AI tách riêng (tutorCalls / tutorCostUsd)
            drafts = rows.Where(x => x.Kind == AiArtifact.KindOptionExplanation && x.Status == AiArtifact.StatusDraft).Sum(x => x.Calls),
            approved = rows.Where(x => x.Kind == AiArtifact.KindOptionExplanation && x.Status == AiArtifact.StatusApproved).Sum(x => x.Calls),
            rejected = rows.Where(x => x.Kind == AiArtifact.KindOptionExplanation && x.Status == AiArtifact.StatusRejected).Sum(x => x.Calls),
            tutorModel = _ai.Options.Tutor.Model,
            tutorCalls = rows.Where(x => x.Kind == AiArtifact.KindTutorHint).Sum(x => x.Calls),
            tutorCostUsd = AiCost.Usd(rows.Where(x => x.Kind == AiArtifact.KindTutorHint).Sum(x => x.Cost)),
            questionDrafts = draftUsage,   // To-be T29
            byModel = rows.GroupBy(x => x.Model).Select(g => new { model = g.Key,
                calls = Calls(g.Where(x => x.Kind != AiArtifact.KindQuestionDraft).Select(x => x.Calls), draftCallsByModel.GetValueOrDefault(g.Key)), costUsd = AiCost.Usd(g.Sum(x => x.Cost)),
                inputTokens = g.Sum(x => x.Input), outputTokens = g.Sum(x => x.Output) }).OrderByDescending(x => x.costUsd).ToList()
        };
    }
}
