using System.Data;
using Microsoft.EntityFrameworkCore;
using Project.Application.DTOs.QuestionDTO;
using Project.Application.Exceptions;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services.Ai;

public sealed record AiQuestionDraftRequest(int? ChapterId, int QuestionLevelId, int QuestionTypeId, int Count, string? Note);
public sealed record AiQuestionDraftCreated(int QuestionId, Guid ArtifactId, string Content);
/// <summary>Kết quả một lần soạn: câu đã tạo (Status 0, chờ duyệt), số câu bị bỏ vì trùng ngân hàng/trùng nhau. CostUsd chỉ Admin thấy.</summary>
public sealed record AiQuestionDraftResult(Guid BatchId, string Model, IReadOnlyList<AiQuestionDraftCreated> Created, int DroppedDuplicates,
    int DroppedInvalid, decimal? CostUsd);
public sealed record AiQuestionDraftItem(int QuestionId, Guid ArtifactId, string Content, int QuestionTypeId, int? ChapterId, string? ChapterName,
    int? QuestionLevelId, string? LevelName, string? Note, int SuggestedMisconceptions, DateTime CreatedAtUtc, string Model);
public sealed record AiQuestionDraftUsage(int Calls, int Created, int Approved, int Discarded, int Pending, decimal CostUsd);

/// <summary>Khóa theo khóa chuỗi trong tiến trình (mỗi khóa một semaphore, tự thu hồi khi không ai giữ) — không chặn nhầm khóa khác.</summary>
internal sealed class KeyedLocks
{
    private readonly Dictionary<string, (SemaphoreSlim Gate, int Refs)> _gates = new(StringComparer.Ordinal);

    public async Task<IDisposable> AcquireAsync(string key, CancellationToken ct)
    {
        SemaphoreSlim gate;
        lock (_gates)
        {
            var entry = _gates.TryGetValue(key, out var e) ? e : (new SemaphoreSlim(1, 1), 0);
            _gates[key] = (entry.Item1, entry.Item2 + 1);
            gate = entry.Item1;
        }
        try { await gate.WaitAsync(ct); }
        catch { Release(key, gate, entered: false); throw; }
        return new Releaser(() => Release(key, gate, entered: true));
    }

    private void Release(string key, SemaphoreSlim gate, bool entered)
    {
        if (entered) gate.Release();
        lock (_gates)
        {
            var e = _gates[key];
            if (e.Refs <= 1) _gates.Remove(key); else _gates[key] = (e.Gate, e.Refs - 1);
        }
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
public sealed record AiQuestionAuditItem(int QuestionId, string Content, int Answers, decimal P, decimal? Discrimination, IReadOnlyList<string> Flags);
/// <summary>Hậu kiểm (Q29-11 a): tỉ lệ bị gắn cờ trong số câu đủ dữ liệu (≥ MinDiscrimination lượt) — câu AI so với câu người viết.</summary>
public sealed record AiQuestionAuditView(int SubjectId, int AiApproved, int AiPending, int AiWithData, int AiFlagged, decimal? AiFlagRate,
    int HumanWithData, int HumanFlagged, decimal? HumanFlagRate, int MinDiscrimination, IReadOnlyList<string> ReviewFlags,
    IReadOnlyList<AiQuestionAuditItem> Items);

/// <summary>
/// To-be T29 (Q29-9/10/11/12 a): AI soạn NHÁP câu loại 1–3 cho một ô chương × mức độ. Câu được lưu Status 0 (không vào đề, luyện tập)
/// kèm nguồn gốc AiArtifacts (questionDraft); giảng viên sửa bằng form cũ rồi duyệt (Status 1, gắn hiểu sai gợi ý) hoặc bỏ (255).
/// Cùng ngân sách tháng / hạn mức ngày với T27 (một lần gọi = một lượt); lỗi đã tính tiền vẫn ghi chi phí; AI_REFUSED / AI_TRUNCATED /
/// AI_BAD_OUTPUT với cùng đầu vào không gọi lại (cache âm như T28). Không gửi dữ liệu học viên.
/// </summary>
public sealed class AiQuestionDraftService
{
    // Review N3: khóa theo người gọi (hạn mức ngày nguyên tử với các lần soạn câu song song của cùng người), theo đầu vào (không trả tiền
    // hai lần cho cùng yêu cầu) và theo môn (lọc trùng + ghi câu tuần tự trong một môn). Thứ tự lấy khóa cố định: người → đầu vào → môn.
    private static readonly KeyedLocks Locks = new();
    private static readonly string[] NegativeCodes = ["AI_REFUSED", "AI_TRUNCATED", "AI_BAD_OUTPUT"];
    public const string AllDuplicates = "AI_ALL_DUPLICATES";
    private readonly ProjectDACNDbContext _db;
    private readonly AiRuntime _ai;
    private readonly ItemAnalysisQuery _items;
    private readonly ItemAnalysisOptions _itemOptions;

    public AiQuestionDraftService(ProjectDACNDbContext db, AiRuntime ai, ItemAnalysisQuery items, ItemAnalysisOptions itemOptions)
    { _db = db; _ai = ai; _items = items; _itemOptions = itemOptions; }

    private static int StatusOf(string code) => code == "AI_REFUSED" ? 422 : 502;

    private async Task<QuestionDraftRequest> BuildRequestAsync(int subjectId, AiQuestionDraftRequest r, CancellationToken ct)
    {
        if (!AiQuestionDrafts.Supports(r.QuestionTypeId)) throw new AiRequestException(400, "AI_UNSUPPORTED_TYPE");
        if (r.Count is < 1 or > AiQuestionDrafts.MaxCount || r.QuestionLevelId < 1 || r.ChapterId is < 1)
            throw new AiRequestException(400, "AI_DRAFT_INVALID");
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        if (note is { Length: > AiQuestionDrafts.MaxNote }) throw new AiRequestException(400, "AI_DRAFT_NOTE_TOO_LONG");
        var subject = await _db.Subjects.AsNoTracking().Where(s => s.Id == subjectId && s.Status == 1).Select(s => s.Name).FirstOrDefaultAsync(ct)
            ?? throw new AiRequestException(404, "SUBJECT_NOT_FOUND");
        string? chapter = null;
        if (r.ChapterId != null)
            chapter = await _db.Chapters.AsNoTracking().Where(c => c.Id == r.ChapterId && c.SubjectId == subjectId && c.Status != 255)
                .Select(c => c.Name).FirstOrDefaultAsync(ct) ?? throw new AiRequestException(400, "CHAPTER_INVALID");
        var level = await _db.QuestionLevels.AsNoTracking().Where(l => l.Id == r.QuestionLevelId && l.Status == true).Select(l => l.Name)
            .FirstOrDefaultAsync(ct) ?? throw new AiRequestException(400, "LEVEL_INVALID");
        // Câu mẫu của chính ô (cùng chương nếu có, cùng mức độ, loại 1–3, đang hoạt động) — tối đa 3, ưu tiên cùng loại, Id nhỏ (ổn định cho cache)
        var examples = await _db.Questions.AsNoTracking().Include(q => q.Answers)
            .Where(q => q.SubjectId == subjectId && q.Status == 1 && q.QuestionLevelId == r.QuestionLevelId &&
                (r.ChapterId == null || q.ChapterId == r.ChapterId) && q.QuestionTypeId >= 1 && q.QuestionTypeId <= 3)
            .OrderBy(q => q.QuestionTypeId == r.QuestionTypeId ? 0 : 1).ThenBy(q => q.Id).Take(AiQuestionDrafts.MaxExamples).ToListAsync(ct);
        var misconceptions = await _db.Misconceptions.AsNoTracking()
            .Where(m => m.SubjectId == subjectId && m.Status == 1 && (m.ChapterId == null || r.ChapterId == null || m.ChapterId == r.ChapterId))
            .OrderBy(m => m.Id).Take(AiQuestionDrafts.MaxMisconceptions)
            .Select(m => new AiDraftMisconception(m.Id, m.Name, m.Description)).ToListAsync(ct);
        return new QuestionDraftRequest(subjectId, subject, chapter, level, r.QuestionTypeId, r.Count, note,
            examples.Select(q => new AiDraftExample(q.Content.Trim(), q.Answers.Where(a => a.Status == 1).OrderBy(a => a.Id)
                .Select(a => new AiDraftExampleOption(a.Content.Trim(), a.IsCorrect)).ToList())).ToList(), misconceptions);
    }

    public async Task<AiQuestionDraftResult> GenerateAsync(int subjectId, AiQuestionDraftRequest? body, Guid actor, bool admin,
        CancellationToken ct, Func<bool>? allowCall = null)
    {
        if (!_ai.Enabled) throw new AiRequestException(503, "AI_DISABLED");
        if (body == null) throw new AiRequestException(400, "AI_DRAFT_INVALID");
        var request = await BuildRequestAsync(subjectId, body, ct);
        var o = _ai.Options;
        var hash = AiQuestionDraftPrompts.Hash(request, o.Model);
        using var actorLock = await Locks.AcquireAsync("actor:" + actor.ToString("N"), ct);
        using var inputLock = await Locks.AcquireAsync("input:" + hash, ct);   // bấm hai lần không trả tiền hai lần cùng lúc
        {
            var last = await _db.AiArtifacts.AsNoTracking()
                .Where(x => x.Kind == AiArtifact.KindQuestionDraft && x.SubjectId == subjectId && x.InputHash == hash)
                .OrderByDescending(x => x.CreatedAtUtc).Select(x => new { x.QuestionId, x.ContentJson }).FirstOrDefaultAsync(ct);
            if (last is { QuestionId: null } && AiTutorOutput.ErrorCode(last.ContentJson) is { } prior && NegativeCodes.Contains(prior))
                throw new AiRequestException(StatusOf(prior), prior);
            if (allowCall != null && !allowCall()) throw new AiRequestException(429, "AI_RATE_LIMITED");
            var now = DateTime.UtcNow;
            if (await _db.AiArtifacts.Where(x => x.CreatedAtUtc >= new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc))
                    .SumAsync(x => (long?)x.CostMicroUsd, ct) >= AiCost.BudgetMicroUsd(o))
                throw new AiRequestException(429, "AI_BUDGET_EXCEEDED");
            if (await AiExplanationStore.TeacherCallsTodayAsync(_db, actor, now) >= o.PerUserDailyLimit)
                throw new AiRequestException(429, "AI_DAILY_LIMIT");

            var batch = Guid.NewGuid();
            AiCallResult<IReadOnlyList<AiDraftQuestion>> result;
            try { result = await _ai.Gateway!.GenerateQuestionDraftsAsync(request, ct); }
            catch (AiGatewayException e)
            {
                if (e.Usage != null)   // đã tính tiền: ghi chi phí + cache âm (không gắn câu nào)
                {
                    _db.AiArtifacts.Add(Row(batch, subjectId, null, AiArtifact.StatusRejected, e.Usage.Model, hash, AiTutorOutput.SerializeError(e.Code),
                        e.Usage.InputTokens, e.Usage.OutputTokens, e.Usage.CacheReadTokens, actor));
                    await _db.SaveChangesAsync(CancellationToken.None);
                }
                throw new AiRequestException(StatusOf(e.Code), e.Code);
            }
            using var subjectLock = await Locks.AcquireAsync("subject:" + subjectId, CancellationToken.None);
            return await SaveDraftsAsync(subjectId, body, request, result, batch, hash, actor, admin);
        }
    }

    private AiArtifact Row(Guid batch, int subjectId, int? questionId, string status, string model, string hash, string content,
        int input, int output, int cacheRead, Guid actor) => new()
    {
        Id = Guid.NewGuid(), Kind = AiArtifact.KindQuestionDraft, QuestionId = questionId, SubjectId = subjectId, BatchId = batch, Status = status,
        Model = model.Length <= 100 ? model : model[..100], PromptVersion = AiQuestionDraftPrompts.Version, InputHash = hash, ContentJson = content,
        InputTokens = input, OutputTokens = output, CacheReadTokens = cacheRead,
        CostMicroUsd = AiCost.MicroUsd(_ai.Options, input, output, cacheRead), CreatedBy = actor, CreatedAtUtc = DateTime.UtcNow
    };

    /// <summary>
    /// Lọc trùng (so với câu chưa xóa của môn và giữa các câu vừa sinh), kiểm lại theo luật ngân hàng (QuestionService.Validate), tạo câu
    /// Status 0 + một AiArtifact mỗi câu (dòng đầu mang toàn bộ token/chi phí của lần gọi). Không tạo được câu nào → một dòng không gắn câu.
    /// </summary>
    private async Task<AiQuestionDraftResult> SaveDraftsAsync(int subjectId, AiQuestionDraftRequest body, QuestionDraftRequest request,
        AiCallResult<IReadOnlyList<AiDraftQuestion>> result, Guid batch, string hash, Guid actor, bool admin)
    {
        var existing = (await _db.Questions.AsNoTracking().Where(q => q.SubjectId == subjectId && q.Status != 255).Select(q => q.Content)
            .ToListAsync()).Select(AiQuestionDrafts.Normalize).ToHashSet();
        var duplicates = 0; var invalid = 0;
        var accepted = new List<AiDraftQuestion>();
        foreach (var q in result.Value)
        {
            // Review N6: chỉ câu hợp lệ mới chiếm chỗ trong tập trùng (câu sai khuôn không chặn câu hợp lệ cùng nội dung)
            if (existing.Contains(AiQuestionDrafts.Normalize(q.Content))) { duplicates++; continue; }
            try
            {
                QuestionService.Validate(new QuestionCreateDto
                {
                    Content = q.Content, Status = 0, SubjectId = subjectId, QuestionTypeId = body.QuestionTypeId, QuestionLevelId = body.QuestionLevelId,
                    ChapterId = body.ChapterId, Explanation = q.Explanation,
                    Answers = q.Options.Select(x => new QuestionAnswerInputDto { Content = x.Content, IsCorrect = x.IsCorrect, Explanation = x.Explanation }).ToList()
                });
                existing.Add(AiQuestionDrafts.Normalize(q.Content));
                accepted.Add(q);
            }
            catch (BadRequestException) { invalid++; }
        }

        var now = DateTime.UtcNow;
        var created = new List<(Question Question, AiArtifact Artifact)>();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var first = true;
        foreach (var q in accepted)
        {
            var question = new Question
            {
                Content = q.Content, Status = 0, SubjectId = subjectId, QuestionTypeId = body.QuestionTypeId, QuestionLevelId = body.QuestionLevelId,
                ChapterId = body.ChapterId, Explanation = q.Explanation, CreatedBy = actor, CreatedAt = now, CreatedDate = now,
                Answers = q.Options.Select(x => new Answer
                {
                    Content = x.Content, IsCorrect = x.IsCorrect, Explanation = x.Explanation, Status = 1, CreatedBy = actor, CreatedAt = now
                }).ToList()
            };
            _db.Questions.Add(question);
            await _db.SaveChangesAsync(CancellationToken.None);
            var artifact = Row(batch, subjectId, question.Id, AiArtifact.StatusDraft, result.Model, hash,
                AiQuestionDraftOutput.Serialize(q, request.Note),
                first ? result.InputTokens : 0, first ? result.OutputTokens : 0, first ? result.CacheReadTokens : 0, actor);
            first = false;
            _db.AiArtifacts.Add(artifact);
            created.Add((question, artifact));
        }
        AiArtifact? costRow = null;
        if (created.Count == 0)
        {
            costRow = Row(batch, subjectId, null, AiArtifact.StatusRejected, result.Model, hash, AiTutorOutput.SerializeError(AllDuplicates),
                result.InputTokens, result.OutputTokens, result.CacheReadTokens, actor);
            _db.AiArtifacts.Add(costRow);
        }
        await _db.SaveChangesAsync(CancellationToken.None);   // đã trả tiền → luôn ghi, kể cả khi client hủy
        await tx.CommitAsync(CancellationToken.None);
        var cost = created.Sum(x => x.Artifact.CostMicroUsd) + (costRow?.CostMicroUsd ?? 0);
        return new AiQuestionDraftResult(batch, result.Model,
            created.Select(x => new AiQuestionDraftCreated(x.Question.Id, x.Artifact.Id, x.Question.Content)).ToList(),
            duplicates, invalid, admin ? AiCost.Usd(cost) : null);
    }

    /// <summary>Câu AI chờ duyệt của môn (câu còn Status 0 và nháp chưa duyệt/bỏ), mới nhất trước.</summary>
    public async Task<IReadOnlyList<AiQuestionDraftItem>> PendingAsync(int subjectId, CancellationToken ct)
    {
        var rows = await _db.AiArtifacts.AsNoTracking()
            .Where(a => a.Kind == AiArtifact.KindQuestionDraft && a.SubjectId == subjectId && a.Status == AiArtifact.StatusDraft && a.QuestionId != null)
            .Join(_db.Questions.Where(q => q.Status == 0), a => a.QuestionId, q => q.Id, (a, q) => new
            {
                a.Id, QuestionId = q.Id, q.Content, q.QuestionTypeId, q.ChapterId, ChapterName = q.Chapter != null ? q.Chapter.Name : null,
                q.QuestionLevelId, LevelName = q.QuestionLevel != null ? q.QuestionLevel.Name : null, a.ContentJson, a.CreatedAtUtc, a.Model
            })
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.QuestionId).Take(200).ToListAsync(ct);
        return rows.Select(x => new AiQuestionDraftItem(x.QuestionId, x.Id, ClassReportQuery.Shorten(x.Content), x.QuestionTypeId, x.ChapterId,
            x.ChapterName, x.QuestionLevelId, x.LevelName, NoteOf(x.ContentJson), AiQuestionDraftOutput.Suggestions(x.ContentJson).Count,
            DateTime.SpecifyKind(x.CreatedAtUtc, DateTimeKind.Utc), x.Model)).ToList();
    }

    private static string? NoteOf(string json)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(json)?["note"]?.GetValue<string>(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Khóa câu + nháp đang chờ của câu (UPDLOCK) trong transaction đang mở.</summary>
    private async Task<(Question Question, AiArtifact Artifact)> LockDraftAsync(int questionId)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Questions WITH (UPDLOCK, ROWLOCK) WHERE Id = {questionId}");
        var artifact = await _db.AiArtifacts.FromSqlInterpolated(
                $"SELECT * FROM dbo.AiArtifacts WITH (UPDLOCK, ROWLOCK) WHERE QuestionId = {questionId} AND Kind = N'questionDraft' AND Status = N'draft'")
            .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync();
        var question = await _db.Questions.Include(q => q.Answers).FirstOrDefaultAsync(q => q.Id == questionId);
        if (question == null || question.Status == 255 || artifact == null) throw new AiRequestException(404, "AI_DRAFT_NOT_FOUND");
        if (question.Status != 0) throw new AiRequestException(409, "AI_DRAFT_NOT_PENDING");
        return (question, artifact);
    }

    /// <summary>
    /// Duyệt (Q29-10 a): câu → Status 1 (vào bộ chọn/luyện tập), nháp → approved; gắn hiểu sai gợi ý vào phương án SAI còn trùng nội dung
    /// (sau trim, không phân biệt hoa thường), hiểu sai còn hoạt động cùng môn, phương án chưa có liên kết. Trả số liên kết đã gắn.
    /// </summary>
    public async Task<int> ApproveAsync(int questionId, Guid actor)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var (question, artifact) = await LockDraftAsync(questionId);
        var now = DateTime.UtcNow;
        question.Status = 1; question.UpdatedBy = actor; question.UpdatedAt = now;
        artifact.Status = AiArtifact.StatusApproved; artifact.ReviewedBy = actor; artifact.ReviewedAtUtc = now;
        var linked = 0;
        var suggestions = AiQuestionDraftOutput.Suggestions(artifact.ContentJson);
        if (suggestions.Count > 0 && OptionExplanations.Supports(question.QuestionTypeId))
        {
            var ids = suggestions.Select(s => s.MisconceptionId).Distinct().ToList();
            var valid = await _db.Misconceptions.Where(m => ids.Contains(m.Id) && m.SubjectId == question.SubjectId && m.Status == 1)
                .Select(m => m.Id).ToListAsync();
            var answers = question.Answers.Where(a => a.Status == 1 && !a.IsCorrect).ToList();
            var answerIds = answers.Select(a => a.Id).ToList();
            var taken = (await _db.AnswerMisconceptions.Where(x => answerIds.Contains(x.AnswerId)).Select(x => x.AnswerId).ToListAsync()).ToHashSet();
            foreach (var (content, misconceptionId) in suggestions)
            {
                if (!valid.Contains(misconceptionId)) continue;
                var answer = answers.FirstOrDefault(a => !taken.Contains(a.Id) && string.Equals(a.Content.Trim(), content.Trim(), StringComparison.OrdinalIgnoreCase));
                if (answer == null) continue;
                _db.AnswerMisconceptions.Add(new AnswerMisconception { AnswerId = answer.Id, MisconceptionId = misconceptionId, CreatedBy = actor, CreatedAt = now });
                taken.Add(answer.Id); linked++;
            }
        }
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return linked;
    }

    /// <summary>Bỏ nháp: câu → 255 (xóa mềm), nháp → rejected. Chi phí vẫn giữ trong AiArtifacts.</summary>
    public async Task DiscardAsync(int questionId, Guid actor)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var (question, artifact) = await LockDraftAsync(questionId);
        var now = DateTime.UtcNow;
        question.Status = 255; question.UpdatedBy = actor; question.UpdatedAt = now;
        artifact.Status = AiArtifact.StatusRejected; artifact.ReviewedBy = actor; artifact.ReviewedAtUtc = now;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>Hậu kiểm theo môn (Q29-11 a) từ số liệu bài thi của môn (cùng nguồn với p của bộ chọn câu).</summary>
    public async Task<AiQuestionAuditView> AuditAsync(int subjectId, CancellationToken ct)
    {
        if (!await _db.Subjects.AsNoTracking().AnyAsync(s => s.Id == subjectId && s.Status != 255, ct)) throw new AiRequestException(404, "SUBJECT_NOT_FOUND");
        var subjectQuestions = await _db.Questions.AsNoTracking().Where(q => q.SubjectId == subjectId && q.Status == 1)
            .Select(q => new { q.Id, q.Content }).ToDictionaryAsync(q => q.Id, q => q.Content, ct);
        var aiIds = await _items.AiQuestionIdsAsync(subjectQuestions.Keys.ToList(), ct);
        var pending = await _db.AiArtifacts.AsNoTracking().CountAsync(a => a.Kind == AiArtifact.KindQuestionDraft && a.SubjectId == subjectId &&
            a.Status == AiArtifact.StatusDraft && a.QuestionId != null && _db.Questions.Any(q => q.Id == a.QuestionId && q.Status == 0), ct);
        var stats = (await _items.SubjectStatsAsync(subjectId, ct)).Where(s => subjectQuestions.ContainsKey(s.QuestionId) && !s.LowData).ToList();
        var ai = stats.Where(s => aiIds.Contains(s.QuestionId)).ToList();
        var human = stats.Where(s => !aiIds.Contains(s.QuestionId)).ToList();
        bool Flagged(ItemStat s) => ItemAnalysis.NeedsAiReview(s.Flags, s.LowData);
        decimal? Rate(int flagged, int total) => total == 0 ? null : Math.Round((decimal)flagged / total, 3);
        var aiFlagged = ai.Where(Flagged).ToList();
        var humanFlagged = human.Count(Flagged);
        return new AiQuestionAuditView(subjectId, aiIds.Count, pending, ai.Count, aiFlagged.Count, Rate(aiFlagged.Count, ai.Count),
            human.Count, humanFlagged, Rate(humanFlagged, human.Count), _itemOptions.MinDiscrimination, ItemAnalysis.AiReviewFlags,
            aiFlagged.OrderByDescending(s => s.Flags.Contains(ItemAnalysis.SuspectKey)).ThenBy(s => s.Discrimination ?? 0)
                .Select(s => new AiQuestionAuditItem(s.QuestionId, ClassReportQuery.Shorten(subjectQuestions[s.QuestionId]), s.Answers, s.P,
                    s.Discrimination, s.Flags.Where(ItemAnalysis.AiReviewFlags.Contains).ToList())).ToList());
    }

    public static async Task<AiQuestionDraftUsage> UsageAsync(ProjectDACNDbContext db, DateTime monthStart)
    {
        var rows = await db.AiArtifacts.AsNoTracking().Where(x => x.Kind == AiArtifact.KindQuestionDraft && x.CreatedAtUtc >= monthStart)
            .Select(x => new { x.BatchId, x.QuestionId, x.Status, x.CostMicroUsd }).ToListAsync();
        return new AiQuestionDraftUsage(
            rows.Select(x => x.BatchId).Distinct().Count(),
            rows.Count(x => x.QuestionId != null),
            rows.Count(x => x.QuestionId != null && x.Status == AiArtifact.StatusApproved),
            rows.Count(x => x.QuestionId != null && x.Status == AiArtifact.StatusRejected),
            rows.Count(x => x.QuestionId != null && x.Status == AiArtifact.StatusDraft),
            AiCost.Usd(rows.Sum(x => x.CostMicroUsd)));
    }
}
