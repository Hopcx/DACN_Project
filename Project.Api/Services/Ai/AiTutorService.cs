using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Domain.ValueObjects;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services.Ai;

/// <summary>Học viên hỏi gia sư cho một câu: ngữ cảnh (nguồn + phiên/lượt) và câu (Id câu trong snapshot hoặc Id câu ngân hàng với sổ lỗi sai).</summary>
public sealed record TutorRequest(string? Source, Guid? ContextId, Guid? ItemId, int? QuestionId);
public sealed record TutorEventItem(Guid? ItemId, int? QuestionId);
public sealed record TutorEventRequest(string? Source, Guid? ContextId, string? Action, Guid? ArtifactId, IReadOnlyList<TutorEventItem>? Items);

/// <summary>
/// Kết quả cho học viên. Fallback = true: không có nội dung AI (hết hạn mức / ngân sách, lỗi AI, bản đã bị ẩn) — FE lùi về lời giải tĩnh
/// (Q28-7 a), Reason là mã lý do. Reviewed = giảng viên đã duyệt (bỏ nhãn "chưa kiểm duyệt").
/// </summary>
public sealed record TutorView(bool Fallback, string? Reason, Guid? ArtifactId, bool Reviewed, TutorHint? Content, bool Cached);
public sealed record TutorHintAdminView(Guid Id, string Status, string SelectionKey, IReadOnlyList<string> Selected, TutorHint Content,
    TutorHint Original, bool Edited, string Model, decimal? CostUsd, DateTime CreatedAtUtc, DateTime? ReviewedAtUtc,
    int Opened, int Helpful, int NotHelpful, int Reports);

/// <summary>
/// To-be T28: gia sư AI "Vì sao em sai?" (Q28-1…9 a). Ngữ cảnh truy hồi có cấu trúc từ snapshot lượt làm / ngân hàng (không vector).
/// Rào chắn theo trạng thái: đang có lượt thi chưa nộp → 403 AI_TUTOR_LOCKED_EXAM; chỉ câu SAI, loại 1–3, ở chỗ đã được xem đáp án.
/// Cache dùng chung giữa học viên theo mã băm (câu + lựa chọn + model + prompt); bản bị báo sai / bị ẩn không đến học viên và không sinh lại.
/// Hết hạn mức / ngân sách / lỗi AI → Fallback (không lỗi) để FE hiện lời giải tĩnh.
/// </summary>
public sealed class AiTutorService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // Review N1: khóa theo mã băm đầu vào (chia 64 ngăn cố định) — các lựa chọn khác nhau của cùng câu không phải xếp hàng chờ nhau,
    // bộ nhớ không tăng theo số câu. Chỉ trong một tiến trình (triển khai hiện chạy một instance).
    private static readonly SemaphoreSlim[] HashLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly ProjectDACNDbContext _db;
    private readonly AiRuntime _ai;
    public AiTutorService(ProjectDACNDbContext db, AiRuntime ai) { _db = db; _ai = ai; }

    /// <summary>Một phương án ở mức ngân hàng (Id = Answers.Id).</summary>
    private sealed record ItemOption(int AnswerId, string Content, bool IsCorrect, string? Explanation);

    /// <summary>Câu đã xác định quyền: Id câu ngân hàng, môn, nội dung/phương án (theo snapshot hoặc ngân hàng), lựa chọn (Answers.Id).</summary>
    private sealed record TutorItem(int QuestionId, int SubjectId, int QuestionTypeId, string Content, string? Explanation, int? ChapterId,
        string? Passage, IReadOnlyList<ItemOption> Options, IReadOnlyList<int> Selected);

    /// <summary>Ngữ cảnh đã tải một lần (snapshot + bài làm) — dùng cho nhiều câu (sự kiện "shown" theo lô).</summary>
    private sealed class TutorContext
    {
        public string Source = null!;
        public Guid? ContextId;
        public int SubjectId;
        public AttemptSnapshot? Snapshot;
        public Dictionary<Guid, AttemptAnswerDto> Answers = new();
        public HashSet<Guid> Checked = new();
    }

    private sealed record ActionCount(int SubjectId, string Action, int N);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public bool Enabled => _ai.Enabled;

    /// <summary>Khóa theo trạng thái (Q28-4 a): học viên có lượt thi đang làm (chưa nộp, chưa quá hạn) → không dùng gia sư.</summary>
    public async Task<bool> ExamOpenAsync(Guid userId)
    {
        var now = DateTime.UtcNow;
        return await _db.ExamAttempts.AnyAsync(x => x.UserId == userId && x.State == "inProgress" && x.DeadlineUtc > now);
    }

    private async Task<TutorContext> LoadContextAsync(Guid userId, string? source, Guid? contextId)
    {
        if (!AiTutorRules.IsSource(source)) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
        var ctx = new TutorContext { Source = source!, ContextId = contextId };
        switch (source)
        {
            case "practice":
            case "practiceReview":
            {
                if (contextId == null) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
                var row = await _db.PracticeSessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == contextId && x.UserId == userId);
                if (row == null) throw new AiRequestException(404, "AI_TUTOR_CONTEXT_NOT_FOUND");
                if (source == "practice")
                {
                    // Chế độ hiện từng câu, phiên đang làm: chỉ câu đã chốt (đã thấy đáp án)
                    if (row.State != "inProgress" || row.RevealMode != "perQuestion") throw new AiRequestException(403, "AI_TUTOR_NOT_REVEALED");
                    ctx.Checked = (JsonSerializer.Deserialize<List<Guid>>(row.CheckedJson, Json) ?? []).ToHashSet();
                }
                else if (row.State != "finished") throw new AiRequestException(403, "AI_TUTOR_NOT_REVEALED");
                ctx.SubjectId = row.SubjectId;
                ctx.Snapshot = JsonSerializer.Deserialize<AttemptSnapshot>(row.SnapshotJson, Json)!;
                ctx.Answers = (JsonSerializer.Deserialize<List<AttemptAnswerDto>>(row.DraftJson, Json) ?? []).ToDictionary(x => x.QuestionId);
                break;
            }
            case "examReview":
            {
                if (contextId == null) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
                // Cùng điều kiện với GET /web/attempts/{id}/review (đã chốt, chưa hủy, được xem kết quả, lịch đã kết thúc)
                var row = await _db.ExamAttempts.AsNoTracking().Include(x => x.Submission).FirstOrDefaultAsync(x => x.Id == contextId &&
                    x.UserId == userId && _db.ClassExamSchedules.Any(link => link.ExamScheduleId == x.ExamScheduleId &&
                        link.Class.Status == 1 && link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)));
                if (row == null) throw new AiRequestException(404, "AI_TUTOR_CONTEXT_NOT_FOUND");
                if (row.Submission?.VoidedAtUtc != null || row.State == "inProgress" || row.Submission == null || !row.AllowViewResult)
                    throw new AiRequestException(403, "AI_TUTOR_NOT_REVEALED");
                var schedule = await _db.ExamSchedules.AsNoTracking().FirstAsync(x => x.Id == row.ExamScheduleId);
                var now = DateTime.UtcNow;
                if (!schedule.IsTimeUtc || now < Utc(schedule.EndTime) || await AttemptAccommodation.LiveAfterAsync(_db, schedule.Id, now))
                    throw new AiRequestException(403, "AI_TUTOR_NOT_REVEALED");
                var exam = await _db.Exams.AsNoTracking().Where(x => x.Id == row.ExamId).Select(x => (int?)x.SubjectId).FirstOrDefaultAsync();
                ctx.SubjectId = exam ?? 0;
                ctx.Snapshot = JsonSerializer.Deserialize<AttemptSnapshot>(row.SnapshotJson, Json)!;
                ctx.Answers = (JsonSerializer.Deserialize<List<AttemptAnswerDto>>(row.Submission.AnswersJson, Json) ?? []).ToDictionary(x => x.QuestionId);
                break;
            }
            case "notebook":
                if (contextId != null) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
                break;
        }
        return ctx;
    }

    // Sổ lỗi sai: cùng điều kiện với ReviewController (môn còn được luyện, câu còn hoạt động cùng môn) + đang trong sổ
    private Task<ReviewCard?> NotebookCardAsync(Guid userId, int questionId) =>
        _db.ReviewCards.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId && c.SourceQuestionId == questionId && c.InNotebook &&
            _db.Subjects.Any(subject => subject.Id == c.SubjectId && subject.Status == 1 &&
                _db.Classes.Any(cl => cl.Status == 1 && cl.SubjectId == subject.Id &&
                    cl.ClassUsers.Any(member => member.UserId == userId && member.Status == 1))) &&
            _db.Questions.Any(q => q.Id == c.SourceQuestionId && q.SubjectId == c.SubjectId && q.Status == 1));

    /// <param name="full">false: chỉ xác định quyền + Id câu/môn (ghi sự kiện), không tải nội dung.</param>
    private async Task<TutorItem> ResolveItemAsync(Guid userId, TutorContext ctx, Guid? itemId, int? questionId, bool full)
    {
        if (ctx.Source == "notebook")
        {
            if (questionId == null) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
            var card = await NotebookCardAsync(userId, questionId.Value);
            if (card == null) throw new AiRequestException(404, "AI_TUTOR_QUESTION_NOT_FOUND");
            var question = await _db.Questions.AsNoTracking().Include(x => x.Answers).Include(x => x.Group)
                .FirstAsync(x => x.Id == questionId.Value);
            if (!OptionExplanations.Supports(question.QuestionTypeId)) throw new AiRequestException(400, "AI_UNSUPPORTED_TYPE");
            if (!full) return new TutorItem(question.Id, card.SubjectId, question.QuestionTypeId, "", null, null, null, [], []);
            var options = question.Answers.Where(x => x.Status == 1).OrderBy(x => x.Id)
                .Select(a => new ItemOption(a.Id, a.Content.Trim(), a.IsCorrect, a.Explanation)).ToList();
            return new TutorItem(question.Id, card.SubjectId, question.QuestionTypeId, question.Content.Trim(), question.Explanation,
                question.ChapterId, question.Group?.Status == 1 ? question.Group.Content : null, options,
                await LastWrongSelectionAsync(userId, question.Id, options.Select(x => x.AnswerId).ToHashSet()));
        }
        if (itemId == null) throw new AiRequestException(400, "AI_TUTOR_INVALID_SOURCE");
        var q = ctx.Snapshot!.Questions.FirstOrDefault(x => x.Id == itemId);
        if (q == null) throw new AiRequestException(404, "AI_TUTOR_QUESTION_NOT_FOUND");
        if (ctx.Source == "practice" && !ctx.Checked.Contains(q.Id)) throw new AiRequestException(403, "AI_TUTOR_NOT_REVEALED");
        if (!OptionExplanations.Supports(q.QuestionTypeId)) throw new AiRequestException(400, "AI_UNSUPPORTED_TYPE");
        var answer = ctx.Answers.GetValueOrDefault(q.Id) ?? new AttemptAnswerDto(q.Id, Array.Empty<Guid>());
        if (AnswerGrading.IsCorrect(q, answer)) throw new AiRequestException(400, "AI_TUTOR_NOT_WRONG");
        var selected = answer.SelectedAnswerIds.ToHashSet();
        var group = q.GroupId == null ? null : ctx.Snapshot.Groups?.FirstOrDefault(x => x.Id == q.GroupId);
        return new TutorItem(q.SourceQuestionId, ctx.SubjectId, q.QuestionTypeId, q.Content.Trim(), q.Explanation, q.ChapterId,
            group?.Content,
            q.Options.Select(o => new ItemOption(o.SourceAnswerId, o.Content.Trim(), o.IsCorrect, o.Explanation)).ToList(),
            q.Options.Where(o => selected.Contains(o.Id)).Select(o => o.SourceAnswerId).ToList());
    }

    /// <summary>
    /// Sổ lỗi sai không lưu lựa chọn: lấy lựa chọn ở lần sai gần nhất (QuestionOutcomes.SelectedAnswerIdsJson đã là Id phương án
    /// ngân hàng — QuestionOutcomeWriter ghi SelectedSourceAnswerIds). Phương án đã ẩn bị bỏ; không đọc được → rỗng = "không biết lựa chọn".
    /// </summary>
    private async Task<IReadOnlyList<int>> LastWrongSelectionAsync(Guid userId, int questionId, IReadOnlySet<int> activeAnswerIds)
    {
        var json = await _db.QuestionOutcomes.AsNoTracking()
            .Where(x => x.UserId == userId && x.SourceQuestionId == questionId && !x.IsCorrect)
            .OrderByDescending(x => x.FinishedAtUtc).Select(x => x.SelectedAnswerIdsJson).FirstOrDefaultAsync();
        if (json == null) return [];
        try { return (JsonSerializer.Deserialize<List<int>>(json, Json) ?? []).Where(activeAnswerIds.Contains).Distinct().ToList(); }
        catch (JsonException) { return []; }
    }

    private async Task<TutorHintRequest> BuildRequestAsync(TutorItem item)
    {
        var ids = item.Options.Select(x => x.AnswerId).ToList();
        var misconceptions = await _db.AnswerMisconceptions.AsNoTracking()
            .Where(x => ids.Contains(x.AnswerId) && x.Misconception.Status == 1)
            .Select(x => new { x.AnswerId, x.Misconception.Name, x.Misconception.Description })
            .ToListAsync();
        var byAnswer = misconceptions.GroupBy(x => x.AnswerId).ToDictionary(g => g.Key, g =>
        {
            var m = g.First();
            return string.IsNullOrWhiteSpace(m.Description) ? m.Name : m.Name + ": " + m.Description.Trim();
        });
        var subject = await _db.Subjects.Where(x => x.Id == item.SubjectId).Select(x => x.Name).FirstOrDefaultAsync() ?? "";
        var chapter = item.ChapterId == null ? null : await _db.Chapters.Where(x => x.Id == item.ChapterId).Select(x => x.Name).FirstOrDefaultAsync();
        var selected = item.Selected.ToHashSet();
        return new TutorHintRequest(item.QuestionId, item.QuestionTypeId, subject, chapter, item.Content,
            string.IsNullOrWhiteSpace(item.Explanation) ? null : item.Explanation.Trim(), AiTutorRules.TrimPassage(item.Passage),
            item.Options.Select(o => new AiTutorOption(o.AnswerId, o.Content, o.IsCorrect, selected.Contains(o.AnswerId),
                o.IsCorrect ? null : byAnswer.GetValueOrDefault(o.AnswerId),
                string.IsNullOrWhiteSpace(o.Explanation) ? null : o.Explanation.Trim())).ToList());
    }

    private static TutorView Show(AiArtifact a, bool cached) =>
        new(false, null, a.Id, a.Status == AiArtifact.StatusApproved, AiTutorOutput.Deserialize(a.ApprovedContentJson ?? a.ContentJson), cached);

    private static TutorView Fallback(string reason) => new(true, reason, null, false, null, false);

    private static DateTime MonthStart(DateTime now) => new(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <param name="allowCall">Chống bấm liên tục: chỉ hỏi khi sắp gọi AI thật (trúng cache không tính).</param>
    public async Task<TutorView> GetAsync(Guid userId, TutorRequest request, CancellationToken ct, Func<bool>? allowCall = null)
    {
        if (!_ai.Enabled) throw new AiRequestException(503, "AI_DISABLED");
        if (await ExamOpenAsync(userId)) throw new AiRequestException(403, "AI_TUTOR_LOCKED_EXAM");
        var ctx = await LoadContextAsync(userId, request.Source, request.ContextId);
        var item = await ResolveItemAsync(userId, ctx, request.ItemId, request.QuestionId, full: true);
        var hintRequest = await BuildRequestAsync(item);
        var t = _ai.Options.Tutor;
        var hash = AiTutorHash.Of(hintRequest, t.Model, AiTutorPrompts.Version);
        var gate = HashLocks[(int)((uint)StringComparer.Ordinal.GetHashCode(hash) % (uint)HashLocks.Length)];
        await gate.WaitAsync(ct);   // một lần gọi mỗi đầu vào trong tiến trình: hai học viên cùng lựa chọn không trả tiền hai lần
        try
        {
            var existing = await _db.AiArtifacts.AsNoTracking()
                .Where(x => x.QuestionId == item.QuestionId && x.Kind == AiArtifact.KindTutorHint && x.InputHash == hash)
                .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
            var approved = existing.FirstOrDefault(x => x.Status == AiArtifact.StatusApproved);
            if (approved != null) return Show(approved, true);
            var draft = existing.FirstOrDefault(x => x.Status == AiArtifact.StatusDraft);
            if (draft != null) return Show(draft, true);
            // Bị báo sai / bị ẩn: không đến học viên và không sinh lại (Q28-5 a) — chờ giảng viên.
            // Review R1: lần gọi hỏng đã trả tiền là cache âm — trả lại đúng mã lỗi, không gọi lại.
            if (existing.Count > 0)
                return Fallback(existing.Select(x => AiTutorOutput.ErrorCode(x.ContentJson)).All(c => c != null)
                    ? AiTutorOutput.ErrorCode(existing[0].ContentJson)! : "AI_TUTOR_HIDDEN");
            if (allowCall != null && !allowCall()) return Fallback("AI_RATE_LIMITED");
            var now = DateTime.UtcNow;
            var spent = await _db.AiArtifacts.Where(x => x.CreatedAtUtc >= MonthStart(now)).SumAsync(x => (long?)x.CostMicroUsd, ct) ?? 0;
            if (spent >= AiCost.BudgetMicroUsd(_ai.Options)) return Fallback("AI_BUDGET_EXCEEDED");
            var dayStart = ReviewRules.EndOfTodayUtc(now).AddDays(-1);   // Review N8: ngày theo giờ Việt Nam như module ôn tập
            var today = await _db.AiArtifacts.CountAsync(x => x.CreatedBy == userId && x.Kind == AiArtifact.KindTutorHint &&
                x.CreatedAtUtc >= dayStart, ct);
            if (today >= t.PerStudentDailyLimit) return Fallback("AI_DAILY_LIMIT");
            AiArtifact Row(AiCallUsage usage, string status, string contentJson) => new()
            {
                Id = Guid.NewGuid(), Kind = AiArtifact.KindTutorHint, QuestionId = item.QuestionId, Status = status,
                Model = usage.Model.Length <= 100 ? usage.Model : usage.Model[..100], PromptVersion = AiTutorPrompts.Version,
                InputHash = hash, SelectionKey = AiTutorRules.SelectionKey(item.Selected), ContentJson = contentJson,
                InputTokens = usage.InputTokens, OutputTokens = usage.OutputTokens, CacheReadTokens = usage.CacheReadTokens,
                CostMicroUsd = AiCost.MicroUsd(t, usage.InputTokens, usage.OutputTokens, usage.CacheReadTokens),
                CreatedBy = userId, CreatedAtUtc = DateTime.UtcNow
            };
            AiCallResult<TutorHint> result;
            try { result = await _ai.Gateway!.GenerateTutorHintAsync(hintRequest, ct); }
            catch (AiGatewayException e)
            {
                // Review R1: nhà cung cấp đã tính tiền (từ chối / bị cắt / sai khuôn) → ghi chi phí vào ngân sách + hạn mức ngày,
                // làm cache âm theo mã băm (ẩn, không đến học viên, không hiện trong danh sách giảng viên)
                if (e.Usage != null)
                {
                    _db.AiArtifacts.Add(Row(e.Usage, AiArtifact.StatusHidden, AiTutorOutput.SerializeError(e.Code)));
                    await _db.SaveChangesAsync(CancellationToken.None);
                }
                return Fallback(e.Code);
            }
            var row = Row(new AiCallUsage(result.Model, result.InputTokens, result.OutputTokens, result.CacheReadTokens),
                AiArtifact.StatusDraft, AiTutorOutput.Serialize(result.Value));
            _db.AiArtifacts.Add(row);
            await _db.SaveChangesAsync(CancellationToken.None);   // đã trả tiền → luôn ghi nguồn gốc/chi phí
            return Show(row, false);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Ghi sự kiện (Q28-8 a). "shown" nhận lô ≤ 100 câu cùng ngữ cảnh (câu không hợp lệ bị bỏ qua); hành động gắn bản tutor cần đúng 1 câu
    /// và ArtifactId thuộc câu đó. Mỗi (học viên, nguồn, ngữ cảnh, câu, hành động[, bản]) ghi một lần; helpful / notHelpful loại trừ nhau.
    /// "report" chuyển bản chưa duyệt sang flagged (ẩn với mọi học viên). Trả số dòng mới.
    /// </summary>
    public async Task<int> RecordEventsAsync(Guid userId, TutorEventRequest request)
    {
        if (!_ai.Enabled) throw new AiRequestException(503, "AI_DISABLED");
        if (await ExamOpenAsync(userId)) throw new AiRequestException(403, "AI_TUTOR_LOCKED_EXAM");   // Review N7: nhất quán với GetAsync
        if (!AiTutorRules.IsAction(request.Action)) throw new AiRequestException(400, "AI_TUTOR_INVALID_EVENT");
        var items = request.Items ?? [];
        if (items.Count is 0 or > AiTutorRules.MaxEventItems) throw new AiRequestException(400, "AI_TUTOR_INVALID_EVENT");
        var artifactAction = AiTutorRules.ArtifactActions.Contains(request.Action);
        if (artifactAction && (request.ArtifactId == null || items.Count != 1)) throw new AiRequestException(400, "AI_TUTOR_INVALID_EVENT");
        var ctx = await LoadContextAsync(userId, request.Source, request.ContextId);
        var resolved = new List<TutorItem>();
        foreach (var it in items.DistinctBy(x => (x.ItemId, x.QuestionId)))
        {
            try { resolved.Add(await ResolveItemAsync(userId, ctx, it.ItemId, it.QuestionId, full: artifactAction)); }
            catch (AiRequestException) when (!artifactAction) { }   // lô "shown": bỏ câu không hợp lệ
        }
        AiArtifact? artifact = null;
        if (artifactAction)
        {
            artifact = await _db.AiArtifacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ArtifactId && x.Kind == AiArtifact.KindTutorHint);
            // Review N5: bản phải đúng câu VÀ đúng lựa chọn của chính học viên ở ngữ cảnh này
            if (artifact == null || artifact.QuestionId != resolved[0].QuestionId ||
                (artifact.SelectionKey ?? "") != AiTutorRules.SelectionKey(resolved[0].Selected) ||
                AiTutorOutput.ErrorCode(artifact.ContentJson) != null)
                throw new AiRequestException(404, "AI_ARTIFACT_NOT_FOUND");
        }
        var now = DateTime.UtcNow;
        var added = 0;
        await using var tx = await _db.Database.BeginTransactionAsync();   // Review N6: xóa sự kiện đối lập + thêm mới cùng một giao dịch
        foreach (var item in resolved.DistinctBy(x => x.QuestionId))
        {
            var artifactId = artifact?.Id;
            var exists = await _db.AiTutorEvents.AnyAsync(x => x.UserId == userId && x.QuestionId == item.QuestionId &&
                x.Source == ctx.Source && x.ContextId == ctx.ContextId && x.Action == request.Action && x.ArtifactId == artifactId);
            if (request.Action is "helpful" or "notHelpful")
            {
                var opposite = request.Action == "helpful" ? "notHelpful" : "helpful";
                await _db.AiTutorEvents.Where(x => x.UserId == userId && x.ArtifactId == artifactId && x.Action == opposite).ExecuteDeleteAsync();
            }
            if (exists) continue;
            _db.AiTutorEvents.Add(new AiTutorEvent
            {
                UserId = userId, QuestionId = item.QuestionId, SubjectId = item.SubjectId, ArtifactId = artifactId,
                Source = ctx.Source, ContextId = ctx.ContextId, Action = request.Action!, AtUtc = now
            });
            added++;
        }
        await _db.SaveChangesAsync();
        // Báo sai chỉ gắn cờ bản CHƯA duyệt (bản đã duyệt là quyết định của giảng viên — FE không hiện nút). Review N3: cập nhật có điều kiện
        // để báo sai đến sau lúc duyệt không ghi đè bản đã duyệt.
        if (request.Action == "report")
            await _db.AiArtifacts.Where(x => x.Id == artifact!.Id && x.Status == AiArtifact.StatusDraft)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AiArtifact.StatusFlagged));
        await tx.CommitAsync();
        return added;
    }

    // ---------- Giảng viên ----------

    /// <summary>Tiền tố JSON của bản ghi lần gọi hỏng (AiTutorOutput.SerializeError) — lọc phía SQL.</summary>
    private const string ErrorPrefix = "{\"error\"";

    /// <summary>Bản gợi ý thật (không phải lần gọi hỏng) để giảng viên duyệt / ẩn.</summary>
    private async Task<AiArtifact> ReviewableAsync(Guid id)
    {
        var a = await _db.AiArtifacts.FirstOrDefaultAsync(x => x.Id == id && x.Kind == AiArtifact.KindTutorHint);
        if (a == null || AiTutorOutput.ErrorCode(a.ContentJson) != null) throw new AiRequestException(404, "AI_ARTIFACT_NOT_FOUND");
        await EnsureQuestionAsync(a.QuestionId!.Value);
        return a;
    }

    private async Task EnsureQuestionAsync(int questionId)
    {
        var status = await _db.Questions.Where(x => x.Id == questionId).Select(x => (byte?)x.Status).FirstOrDefaultAsync();
        if (status == null || status == 255) throw new AiRequestException(404, "QUESTION_NOT_FOUND");
    }

    /// <param name="admin">Review R2: chỉ Admin thấy chi phí từng bản.</param>
    public async Task<IReadOnlyList<TutorHintAdminView>> ListAsync(int questionId, bool admin)
    {
        await EnsureQuestionAsync(questionId);
        var rows = (await _db.AiArtifacts.AsNoTracking().Where(x => x.QuestionId == questionId && x.Kind == AiArtifact.KindTutorHint &&
                !x.ContentJson.StartsWith(ErrorPrefix))
            .OrderByDescending(x => x.CreatedAtUtc).Take(100).ToListAsync())
            .Where(x => AiTutorOutput.ErrorCode(x.ContentJson) == null).ToList();
        var ids = rows.Select(x => x.Id).ToList();
        var counts = await _db.AiTutorEvents.AsNoTracking().Where(x => x.ArtifactId != null && ids.Contains(x.ArtifactId.Value))
            .GroupBy(x => new { x.ArtifactId, x.Action }).Select(g => new { g.Key.ArtifactId, g.Key.Action, N = g.Count() }).ToListAsync();
        var answers = await _db.Answers.AsNoTracking().Where(x => x.QuestionId == questionId).ToDictionaryAsync(x => x.Id, x => x.Content);
        int N(Guid id, string action) => counts.FirstOrDefault(c => c.ArtifactId == id && c.Action == action)?.N ?? 0;
        return rows.Select(a =>
        {
            var original = AiTutorOutput.Deserialize(a.ContentJson);
            var selected = (a.SelectionKey ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s, out var id) && answers.TryGetValue(id, out var c) ? c : "(phương án đã xóa)").ToList();
            return new TutorHintAdminView(a.Id, a.Status, a.SelectionKey ?? "", selected,
                a.ApprovedContentJson == null ? original : AiTutorOutput.Deserialize(a.ApprovedContentJson), original,
                a.ApprovedContentJson != null, a.Model, admin ? AiCost.Usd(a.CostMicroUsd) : null, Utc(a.CreatedAtUtc),
                a.ReviewedAtUtc == null ? null : Utc(a.ReviewedAtUtc.Value),
                N(a.Id, "opened"), N(a.Id, "helpful"), N(a.Id, "notHelpful"), N(a.Id, "report"));
        }).ToList();
    }

    /// <summary>Duyệt (có thể kèm bản sửa): học viên thấy bản đã duyệt, không còn nhãn. Được duyệt lại cả bản bị báo sai / bị ẩn.</summary>
    public async Task<int> ApproveAsync(Guid id, TutorHint? edited, Guid actor)
    {
        var a = await ReviewableAsync(id);
        if (edited != null)
        {
            var normalized = AiTutorOutput.Normalize(edited) ?? throw new AiRequestException(400, "TUTOR_HINT_INVALID");
            a.ApprovedContentJson = AiTutorOutput.Serialize(normalized);
        }
        a.Status = AiArtifact.StatusApproved;
        a.ReviewedBy = actor; a.ReviewedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return a.QuestionId!.Value;
    }

    /// <summary>Ẩn hẳn: không đến học viên, cùng lựa chọn không sinh lại (học viên thấy lời giải tĩnh).</summary>
    public async Task<int> HideAsync(Guid id, Guid actor)
    {
        var a = await ReviewableAsync(id);
        a.Status = AiArtifact.StatusHidden;
        a.ReviewedBy = actor; a.ReviewedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return a.QuestionId!.Value;
    }

    /// <summary>
    /// Mức sử dụng 30 ngày gần nhất (Q28-8 a): tỷ lệ mở / hiện, nấc sâu nhất, hữu ích, báo sai — theo môn, không theo từng học viên.
    /// Chi phí chỉ trả cho Admin.
    /// </summary>
    public async Task<object> UsageAsync(int? subjectId, bool admin)
    {
        var from = DateTime.UtcNow.AddDays(-30);
        var events = _db.AiTutorEvents.AsNoTracking().Where(x => x.AtUtc >= from);
        if (subjectId != null) events = events.Where(x => x.SubjectId == subjectId);
        var byAction = (await events.GroupBy(x => new { x.SubjectId, x.Action })
            .Select(g => new { g.Key.SubjectId, g.Key.Action, N = g.Count() }).ToListAsync())
            .Select(x => new ActionCount(x.SubjectId, x.Action, x.N)).ToList();
        var subjects = await _db.Subjects.AsNoTracking().Where(s => byAction.Select(x => x.SubjectId).Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name);
        object Summary(IEnumerable<ActionCount> rows)
        {
            var list = rows.ToList();
            int C(string action) => list.Where(x => x.Action == action).Sum(x => x.N);
            var shown = C("shown");
            return new
            {
                shown, opened = C("opened"), openRate = shown == 0 ? (decimal?)null : Math.Round((decimal)C("opened") / shown, 4),
                level2 = C("level2"), level3 = C("level3"), helpful = C("helpful"), notHelpful = C("notHelpful"), reports = C("report")
            };
        }
        var artifacts = _db.AiArtifacts.AsNoTracking().Where(x => x.Kind == AiArtifact.KindTutorHint && x.CreatedAtUtc >= from);
        if (subjectId != null) artifacts = artifacts.Where(x => _db.Questions.Any(q => q.Id == x.QuestionId && q.SubjectId == subjectId));
        var generated = await artifacts.CountAsync();
        var failed = await artifacts.CountAsync(x => x.ContentJson.StartsWith(ErrorPrefix));   // Review R1: lần gọi hỏng vẫn tốn tiền
        var cost = admin ? await artifacts.SumAsync(x => (long?)x.CostMicroUsd) ?? 0 : 0;
        var waiting = await _db.AiArtifacts.AsNoTracking().CountAsync(x => x.Kind == AiArtifact.KindTutorHint && x.Status == AiArtifact.StatusFlagged &&
            (subjectId == null || _db.Questions.Any(q => q.Id == x.QuestionId && q.SubjectId == subjectId)));
        return new
        {
            days = 30, enabled = _ai.Enabled, model = _ai.Options.Tutor.Model, total = Summary(byAction),
            generated, failed, flaggedWaiting = waiting, costUsd = admin ? AiCost.Usd(cost) : (decimal?)null,
            bySubject = byAction.GroupBy(x => x.SubjectId).Select(g => new
            { subjectId = g.Key, subjectName = subjects.GetValueOrDefault(g.Key) ?? "", usage = Summary(g) }).ToList()
        };
    }
}
