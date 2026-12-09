using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

// To-be T22 (Q22-3/4): model trả về của phân tích chất lượng câu hỏi — dùng chung cho JSON và Excel. Không chứa đáp án đúng.
// To-be T24 (Q24-4 a): tên hiểu sai gắn với phương án (theo liên kết HIỆN TẠI, gắn sau cache nên sửa liên kết thấy ngay)
public sealed record ItemDistractorView(int AnswerId, string Content, int Count, decimal Rate, decimal? UpperRate, decimal? LowerRate, bool Ineffective,
    int? MisconceptionId = null, string? MisconceptionName = null);

public sealed record ItemAnalysisItemView(int QuestionId, string Content, bool Hidden, string? ChapterName, string? Level, int Answers,
    decimal P, decimal PLow, decimal PHigh, decimal? Discrimination, decimal? IndexD, decimal? KeyUpperRate, decimal? KeyLowerRate,
    int GroupSize, IReadOnlyList<ItemDistractorView> Distractors, IReadOnlyList<ItemWrongText> WrongTexts, IReadOnlyList<string> Flags, bool LowData,
    bool AiOrigin = false);   // To-be T29 (Q29-11 a): câu do AI soạn (đã duyệt) — cờ aiReview khi hậu kiểm không đạt

public sealed record ItemAnalysisScheduleView(int Id, string Label);

public sealed record ItemAnalysisView(int? ClassId, int? ScheduleId, int? QuestionId, DateTime ComputedAtUtc, int AttemptCount,
    int ScheduleCount, ItemAnalysisOptions Thresholds, bool Truncated, IReadOnlyList<ItemAnalysisScheduleView> Schedules,
    IReadOnlyList<ItemAnalysisItemView> Items);

/// <summary>
/// To-be T22 (Q22-2): phân tích chất lượng câu hỏi — chỉ bài thi (lượt đã chốt, chưa hủy). Tính lúc xem, cache trong bộ nhớ
/// <see cref="ItemAnalysisOptions.CacheSeconds"/> giây (quyền kiểm ở controller TRƯỚC khi đọc cache).
/// - Theo lớp: cùng lượt được tính của xếp hạng/báo cáo lớp (mỗi học viên một lượt mỗi lịch); lọc một lịch nếu có scheduleId.
/// - Theo câu (ngân hàng): mọi lượt thi chứa câu, tối đa <see cref="MaxAttemptsPerQuestion"/> lượt gần nhất.
/// Phương án và đáp án đúng theo SNAPSHOT lúc thi (OPENJSON trong SQL); nội dung câu/phương án theo ngân hàng hiện tại.
/// </summary>
public sealed class ItemAnalysisQuery
{
    public const int MaxItems = 500;
    public const int MaxAttemptsPerQuestion = 2000;
    private readonly ProjectDACNDbContext _db;
    private readonly ClassRankingQuery _ranking;
    private readonly ItemAnalysisOptions _options;
    private readonly IMemoryCache _cache;

    public ItemAnalysisQuery(ProjectDACNDbContext db, ClassRankingQuery ranking, ItemAnalysisOptions options, IMemoryCache cache)
    { _db = db; _ranking = ranking; _options = options; _cache = cache; }

    private sealed record Row(Guid SourceId, int SourceQuestionId, int? ChapterId, int? ExamScheduleId, decimal ScoreFraction,
        string SelectedAnswerIdsJson, string? AnswerText);

    // Kiểu kết quả SqlQuery: lớp có setter (EF ánh xạ theo tên cột)
    public sealed class OptionRow
    {
        public int QuestionId { get; set; }
        public int QuestionTypeId { get; set; }
        public int AnswerId { get; set; }
        public bool IsCorrect { get; set; }
    }

    /// <summary>Kết quả tải theo lớp: View, hoặc Error = CLASS_TOO_LARGE / SCHEDULE_NOT_COUNTED.</summary>
    public sealed record ClassLoad(ItemAnalysisView? View, string? Error);

    /// <param name="ranking">Review T22 (3): dữ liệu xếp hạng đã tải (vd. khi xuất Excel) — tránh tải lại.</param>
    /// <param name="useCache">false: bỏ qua cache (xuất Excel — mọi sheet cùng thời điểm, review T22 (8)); kết quả mới vẫn được lưu.</param>
    public async Task<ClassLoad> LoadClassAsync(int classId, int? scheduleId, CancellationToken ct = default,
        ClassRankingData? ranking = null, bool useCache = true)
    {
        var key = $"item-analysis:class:{classId}:{scheduleId?.ToString() ?? "all"}";
        if (useCache && _options.CacheSeconds > 0 && _cache.TryGetValue(key, out ItemAnalysisView? cached)) return new(await DecorateAsync(cached!, ct), null);
        var data = ranking ?? await _ranking.LoadAsync(classId, ct);
        if (data == null) return new(null, "CLASS_TOO_LARGE");
        var schedules = data.Schedules.Where(s => s.Counted)
            .Select(s => new ItemAnalysisScheduleView(s.Id, string.IsNullOrWhiteSpace(s.Title) ? s.ExamName : s.Title.Trim())).ToList();
        // Review T22 (3): kiểm lịch từ dữ liệu xếp hạng đã tải (không dựng phân tích mọi lịch chỉ để kiểm)
        if (scheduleId != null && schedules.All(s => s.Id != scheduleId)) return new(null, "SCHEDULE_NOT_COUNTED");
        var attempts = data.ChosenAttempts.Where(x => scheduleId == null || x.Key.ScheduleId == scheduleId).Select(x => x.Value).Distinct().ToList();
        var view = await BuildAsync(attempts, classId, scheduleId, null, schedules, ct);
        if (_options.CacheSeconds > 0) _cache.Set(key, view, TimeSpan.FromSeconds(_options.CacheSeconds));
        return new(await DecorateAsync(view, ct), null);
    }

    /// <summary>To-be T24: gắn tên hiểu sai (mọi trạng thái, tên ẩn thêm hậu tố) vào phương án nhiễu theo liên kết hiện tại.</summary>
    /// <summary>Gắn thông tin hiện tại (sau cache): nguồn AI (T29) rồi hiểu sai (T24).</summary>
    private async Task<ItemAnalysisView> DecorateAsync(ItemAnalysisView view, CancellationToken ct) =>
        await WithMisconceptionsAsync(await WithAiOriginAsync(view, ct), ct);

    /// <summary>To-be T29: câu AI đã duyệt có trong danh sách.</summary>
    public async Task<HashSet<int>> AiQuestionIdsAsync(IReadOnlyCollection<int> questionIds, CancellationToken ct = default)
    {
        if (questionIds.Count == 0) return [];
        var ids = questionIds.ToList();
        return (await _db.AiArtifacts.AsNoTracking()
            .Where(a => a.Kind == AiArtifact.KindQuestionDraft && a.Status == AiArtifact.StatusApproved && a.QuestionId != null && ids.Contains(a.QuestionId.Value))
            .Select(a => a.QuestionId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
    }

    private async Task<ItemAnalysisView> WithAiOriginAsync(ItemAnalysisView view, CancellationToken ct)
    {
        var ai = await AiQuestionIdsAsync(view.Items.Select(x => x.QuestionId).ToList(), ct);
        return view with
        {
            Items = view.Items.Select(item =>
            {
                var origin = ai.Contains(item.QuestionId);
                var flags = item.Flags.Where(x => x != ItemAnalysis.AiReview).ToList();
                if (origin && ItemAnalysis.NeedsAiReview(flags, item.LowData)) flags.Add(ItemAnalysis.AiReview);
                return item with { AiOrigin = origin, Flags = flags };
            }).ToList()
        };
    }

    public const int MaxAttemptsPerSubject = 3000;

    /// <summary>
    /// To-be T29 (Q29-4 a): số liệu mọi câu của môn từ tối đa <see cref="MaxAttemptsPerSubject"/> lượt thi gần nhất (đã chốt, chưa hủy) —
    /// p thực nghiệm cho bộ chọn câu và cờ hậu kiểm câu AI. Cache như phân tích lớp.
    /// </summary>
    public async Task<IReadOnlyList<ItemStat>> SubjectStatsAsync(int subjectId, CancellationToken ct = default)
    {
        var key = $"item-analysis:subject:{subjectId}";
        if (_options.CacheSeconds > 0 && _cache.TryGetValue(key, out IReadOnlyList<ItemStat>? cached)) return cached!;
        var attempts = await _db.QuestionOutcomes.AsNoTracking()
            .Where(o => o.SourceKind == "exam" && o.SubjectId == subjectId &&
                _db.ExamAttempts.Any(a => a.Id == o.SourceId && a.Submission != null && a.Submission.VoidedAtUtc == null))
            .GroupBy(o => o.SourceId).Select(g => new { Id = g.Key, Finished = g.Max(o => o.FinishedAtUtc) })
            .OrderByDescending(x => x.Finished).ThenBy(x => x.Id).Take(MaxAttemptsPerSubject).Select(x => x.Id).ToListAsync(ct);
        var (_, stats) = await ComputeAsync(attempts, null, ct);
        if (_options.CacheSeconds > 0) _cache.Set(key, stats, TimeSpan.FromSeconds(_options.CacheSeconds));
        return stats;
    }

    private async Task<ItemAnalysisView> WithMisconceptionsAsync(ItemAnalysisView view, CancellationToken ct)
    {
        var answerIds = view.Items.SelectMany(x => x.Distractors.Select(d => d.AnswerId)).Distinct().ToList();
        if (answerIds.Count == 0) return view;
        var links = await _db.AnswerMisconceptions.AsNoTracking().Where(x => answerIds.Contains(x.AnswerId))
            .Select(x => new { x.AnswerId, x.MisconceptionId, x.Misconception.Name, x.Misconception.Status })
            .ToDictionaryAsync(x => x.AnswerId, ct);
        if (links.Count == 0) return view;
        return view with
        {
            Items = view.Items.Select(item => item with
            {
                Distractors = item.Distractors.Select(d => links.TryGetValue(d.AnswerId, out var l)
                    ? d with { MisconceptionId = l.MisconceptionId, MisconceptionName = l.Status == 1 ? l.Name : $"{l.Name} (đã ẩn/tạm ngừng)" }
                    : d with { MisconceptionId = null, MisconceptionName = null }).ToList()
            }).ToList()
        };
    }

    /// <returns>null khi câu không tồn tại.</returns>
    public async Task<ItemAnalysisView?> LoadQuestionAsync(int questionId, CancellationToken ct = default)
    {
        if (!await _db.Questions.AsNoTracking().AnyAsync(q => q.Id == questionId, ct)) return null;
        var key = $"item-analysis:question:{questionId}";
        if (_options.CacheSeconds > 0 && _cache.TryGetValue(key, out ItemAnalysisView? cached)) return await DecorateAsync(cached!, ct);
        var attempts = await _db.QuestionOutcomes.AsNoTracking()
            .Where(o => o.SourceKind == "exam" && o.SourceQuestionId == questionId &&
                _db.ExamAttempts.Any(a => a.Id == o.SourceId && a.Submission != null && a.Submission.VoidedAtUtc == null))
            .GroupBy(o => o.SourceId).Select(g => new { Id = g.Key, Finished = g.Max(o => o.FinishedAtUtc) })
            .OrderByDescending(x => x.Finished).ThenBy(x => x.Id).Take(MaxAttemptsPerQuestion).Select(x => x.Id).ToListAsync(ct);
        var view = await BuildAsync(attempts, null, null, questionId, [], ct);
        if (_options.CacheSeconds > 0) _cache.Set(key, view, TimeSpan.FromSeconds(_options.CacheSeconds));
        return await DecorateAsync(view, ct);
    }

    private async Task<ItemAnalysisView> BuildAsync(List<Guid> attempts, int? classId, int? scheduleId, int? questionId,
        IReadOnlyList<ItemAnalysisScheduleView> schedules, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var (rows, stats) = await ComputeAsync(attempts, questionId, ct);
        return await FinishAsync(now, rows, stats, classId, scheduleId, questionId, schedules, ct);
    }

    private async Task<(List<Row> Rows, IReadOnlyList<ItemStat> Stats)> ComputeAsync(List<Guid> attempts, int? questionId, CancellationToken ct)
    {
        List<Row> rows = attempts.Count == 0 ? []
            : await _db.QuestionOutcomes.AsNoTracking().Where(o => o.SourceKind == "exam" && attempts.Contains(o.SourceId))
                .Select(o => new Row(o.SourceId, o.SourceQuestionId, o.ChapterId, o.ExamScheduleId, o.ScoreFraction, o.SelectedAnswerIdsJson, o.AnswerText))
                .ToListAsync(ct);
        var options = attempts.Count == 0 ? []
            : await _db.Database.SqlQuery<OptionRow>($"""
                SELECT DISTINCT q.sourceQuestionId AS QuestionId, ISNULL(q.questionTypeId, 0) AS QuestionTypeId, o.sourceAnswerId AS AnswerId, CAST(o.isCorrect AS bit) AS IsCorrect
                FROM dbo.ExamAttempts a
                CROSS APPLY OPENJSON(CASE WHEN ISJSON(a.SnapshotJson) = 1 THEN a.SnapshotJson ELSE NULL END, '$.questions')
                    WITH (sourceQuestionId int '$.sourceQuestionId', questionTypeId int '$.questionTypeId', options nvarchar(max) '$.options' AS JSON) q
                CROSS APPLY OPENJSON(q.options) WITH (sourceAnswerId int '$.sourceAnswerId', isCorrect bit '$.isCorrect') o
                WHERE a.Id IN (SELECT CAST(value AS uniqueidentifier) FROM OPENJSON({JsonSerializer.Serialize(attempts)}))
                  AND q.sourceQuestionId IS NOT NULL AND o.sourceAnswerId IS NOT NULL AND o.isCorrect IS NOT NULL
                """).ToListAsync(ct);
        // Phương án nhiễu chỉ có nghĩa với câu chọn đáp án (loại 1–3); câu nối/nhận định dùng items, câu điền ngắn dùng câu trả lời sai
        options = options.Where(x => (questionId == null || x.QuestionId == questionId) &&
            x.QuestionTypeId is QuestionKinds.TrueFalse or QuestionKinds.SingleChoice or QuestionKinds.MultipleChoice).ToList();
        // Một phương án đúng ở bất kỳ snapshot nào thì coi là đáp án (không bao giờ hiện như phương án nhiễu)
        var itemOptions = options.GroupBy(x => (x.QuestionId, x.AnswerId))
            .Select(g => new ItemOption(g.Key.QuestionId, g.Key.AnswerId, g.Any(x => x.IsCorrect))).ToList();
        var responses = rows.Select(r => new ItemResponse(r.SourceId, r.SourceQuestionId, r.ScoreFraction,
            JsonSerializer.Deserialize<int[]>(r.SelectedAnswerIdsJson) ?? [], r.AnswerText)).ToList();

        return (rows, ItemAnalysis.Build(responses, itemOptions, _options));
    }

    private async Task<ItemAnalysisView> FinishAsync(DateTime now, List<Row> rows, IReadOnlyList<ItemStat> stats, int? classId, int? scheduleId,
        int? questionId, IReadOnlyList<ItemAnalysisScheduleView> schedules, CancellationToken ct)
    {
        if (questionId != null) stats = stats.Where(x => x.QuestionId == questionId).ToList();
        var truncated = stats.Count > MaxItems;
        stats = stats.Take(MaxItems).ToList();

        var ids = stats.Select(x => x.QuestionId).ToList();
        var idSet = ids.ToHashSet();   // review T22 (5)
        var chapterOf = rows.Where(r => idSet.Contains(r.SourceQuestionId)).GroupBy(r => r.SourceQuestionId)
            .ToDictionary(g => g.Key, g => g.GroupBy(r => r.ChapterId).OrderByDescending(c => c.Count()).ThenBy(c => c.Key ?? int.MaxValue).First().Key);
        var chapterIds = chapterOf.Values.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var answerIds = stats.SelectMany(x => x.Distractors.Select(d => d.AnswerId)).Distinct().ToList();
        var questions = await _db.Questions.AsNoTracking().Where(q => ids.Contains(q.Id))
            .Select(q => new { q.Id, q.Content, q.Status, Level = q.QuestionLevel != null ? q.QuestionLevel.Name : null })
            .ToDictionaryAsync(q => q.Id, ct);
        var chapters = await _db.Chapters.AsNoTracking().Where(c => chapterIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var answers = await _db.Answers.AsNoTracking().Where(a => answerIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Content }).ToDictionaryAsync(a => a.Id, a => a.Content, ct);

        var items = stats.Select(s =>
        {
            var q = questions.GetValueOrDefault(s.QuestionId);
            var chapterId = chapterOf.GetValueOrDefault(s.QuestionId);
            return new ItemAnalysisItemView(s.QuestionId, q == null ? "(câu đã xóa)" : ClassReportQuery.Shorten(q.Content), q == null || q.Status != 1,
                chapterId == null ? null : chapters.GetValueOrDefault(chapterId.Value) ?? $"#{chapterId}", q?.Level, s.Answers,
                s.P, s.PLow, s.PHigh, s.Discrimination, s.IndexD, s.KeyUpperRate, s.KeyLowerRate, s.GroupSize,
                s.Distractors.Select(d => new ItemDistractorView(d.AnswerId,
                    ClassReportQuery.Shorten(answers.GetValueOrDefault(d.AnswerId) ?? "(phương án đã xóa)"),
                    d.Count, d.Rate, d.UpperRate, d.LowerRate, d.Ineffective)).ToList(),
                s.WrongTexts.Select(w => w with { Text = ClassReportQuery.Shorten(w.Text) }).ToList(), s.Flags, s.LowData);
        }).ToList();
        var scheduleCount = rows.Where(r => r.ExamScheduleId != null).Select(r => r.ExamScheduleId).Distinct().Count();
        return new ItemAnalysisView(classId, scheduleId, questionId, now, rows.Select(r => r.SourceId).Distinct().Count(), scheduleCount,
            _options, truncated, schedules, items);
    }
}
