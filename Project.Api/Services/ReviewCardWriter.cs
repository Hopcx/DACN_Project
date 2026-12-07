using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

/// <summary>
/// To-be T23: áp kết quả từng câu của một nguồn đã chốt vào thẻ ôn + sổ lỗi sai (Q23-1/2/3 a). Không SaveChanges.
/// Người gọi phải đang trong transaction và giữ app lock của học viên (<see cref="PracticeFinalizer.LockAsync"/>).
/// - Câu đã có thẻ: luôn ghi một lần ôn FSRS (đánh giá tự động). Câu chưa có thẻ: chỉ tạo khi sai/đúng một phần.
/// - Mỗi nguồn chỉ áp một lần (<see cref="ReviewCardSource"/>). Outcome cũ hơn lần ôn cuối của thẻ (phát lại lịch sử
///   lệch thứ tự, vd. bài thi áp sau khi lịch kết thúc) không đổi FSRS nhưng câu sai vẫn vào sổ (<see cref="ReviewRules.ApplyLate"/>).
/// </summary>
public static class ReviewCardWriter
{
    public const int HistoryDays = 90;
    public const int MaxSourcesPerSync = 50;   // review T23: giới hạn việc làm trong app lock mỗi lần đọc; phần còn lại áp ở lần sau
    private const int TimedSampleLimit = 500;

    /// <summary>
    /// Review T23: thẻ chọn được vào phiên ôn — câu còn hoạt động cùng môn; câu thuộc đoạn thì đoạn phải hoạt động và
    /// không có câu con nào đang ẩn (đơn vị đoạn chỉ hợp lệ khi đủ câu con, như <c>GroupedSelection.Units</c>).
    /// Dùng chung cho tổng quan "Ôn tập hôm nay" và tạo phiên ôn để số "đến hạn" khớp với phiên tạo được.
    /// </summary>
    public static IQueryable<ReviewCard> Selectable(ProjectDACNDbContext db, IQueryable<ReviewCard> cards) =>
        cards.Where(c => db.Questions.Any(q => q.Id == c.SourceQuestionId && q.SubjectId == c.SubjectId && q.Status == 1 &&
            (q.GroupId == null || (db.QuestionGroups.Any(g => g.Id == q.GroupId && g.Status == 1) &&
                !db.Questions.Any(s => s.GroupId == q.GroupId && s.Status != 1 && s.Status != 255)))));

    private sealed class TimeRow { public int SourceQuestionId { get; set; } public int TimeMs { get; set; } }

    /// <summary>Áp một nguồn. Trả true nếu vừa áp (false: đã áp trước đó hoặc nguồn chưa có outcome).</summary>
    public static async Task<bool> ApplySourceAsync(ProjectDACNDbContext db, Guid userId, string kind, Guid sourceId,
        DateTime nowUtc, CancellationToken ct = default)
    {
        if (db.ReviewCardSources.Local.Any(x => x.UserId == userId && x.SourceKind == kind && x.SourceId == sourceId) ||
            await db.ReviewCardSources.AnyAsync(x => x.UserId == userId && x.SourceKind == kind && x.SourceId == sourceId, ct))
            return false;
        // Lúc chốt phiên: outcome vừa thêm còn trong change tracker (chưa lưu)
        var outcomes = db.QuestionOutcomes.Local.Where(x => x.SourceKind == kind && x.SourceId == sourceId && x.UserId == userId).ToList();
        if (outcomes.Count == 0)
            outcomes = await db.QuestionOutcomes.AsNoTracking()
                .Where(x => x.SourceKind == kind && x.SourceId == sourceId && x.UserId == userId).ToListAsync(ct);
        if (outcomes.Count == 0) return false;

        var subjectId = outcomes[0].SubjectId;
        var finishedAt = DateTime.SpecifyKind(outcomes[0].FinishedAtUtc, DateTimeKind.Utc);
        var ids = outcomes.Select(x => x.SourceQuestionId).Distinct().ToList();
        var cards = await db.ReviewCards.Where(x => x.UserId == userId && ids.Contains(x.SourceQuestionId)).ToListAsync(ct);
        var byQuestion = cards.ToDictionary(x => x.SourceQuestionId);
        foreach (var local in db.ReviewCards.Local.Where(x => x.UserId == userId && ids.Contains(x.SourceQuestionId)))
            byQuestion.TryAdd(local.SourceQuestionId, local);
        var medians = await MediansAsync(db, ids, ct);
        var examAt = await NextExamAsync(db, userId, subjectId, nowUtc, ct);
        // To-be T24 (Q24-6 a): hiểu sai (đang hoạt động) của phương án đã chọn ở các câu sai
        var selectedOf = outcomes.Where(x => x.ScoreFraction < 1)
            .GroupBy(x => x.SourceQuestionId).ToDictionary(g => g.Key, g => JsonSerializer.Deserialize<int[]>(g.First().SelectedAnswerIdsJson) ?? []);
        var pickedIds = selectedOf.Values.SelectMany(x => x).Distinct().ToList();
        var linkRows = pickedIds.Count == 0 ? []
            : await db.AnswerMisconceptions.AsNoTracking().Where(x => pickedIds.Contains(x.AnswerId) && x.Misconception.Status == 1 && !x.Answer.IsCorrect &&
                    ids.Contains(x.Answer.QuestionId))
                .Select(x => new { x.AnswerId, x.MisconceptionId, x.Answer.QuestionId }).ToListAsync(ct);
        // Phương án phải thuộc đúng câu của outcome
        var misconceptionOf = linkRows.Where(x => selectedOf.TryGetValue(x.QuestionId, out var s) && s.Contains(x.AnswerId))
            .ToDictionary(x => x.AnswerId, x => x.MisconceptionId);

        foreach (var outcome in outcomes.GroupBy(x => x.SourceQuestionId).Select(g => g.First()).OrderBy(x => x.SourceQuestionId))
        {
            byQuestion.TryGetValue(outcome.SourceQuestionId, out var card);
            if (card == null && outcome.ScoreFraction >= 1) continue;
            if (card == null)
            {
                card = new ReviewCard
                {
                    UserId = userId, SourceQuestionId = outcome.SourceQuestionId, SubjectId = subjectId,
                    DueAtUtc = finishedAt, Origin = ReviewRules.OriginWrong, CreatedAtUtc = nowUtc, UpdatedAtUtc = nowUtc
                };
                db.ReviewCards.Add(card);
                byQuestion[outcome.SourceQuestionId] = card;
            }
            if (card.LastReviewAtUtc is { } last && DateTime.SpecifyKind(last, DateTimeKind.Utc) > finishedAt)
            {
                // Review T23: đến muộn → bỏ FSRS nhưng câu sai vẫn vào sổ
                FromNotebook(card, ReviewRules.ApplyLate(ToNotebook(card), outcome.ScoreFraction, outcome.Confidence, kind, finishedAt));
                card.UpdatedAtUtc = nowUtc;
            }
            else
                Review(card, outcome.ScoreFraction, outcome.Confidence, outcome.TimeOnQuestionMs,
                    medians.GetValueOrDefault(outcome.SourceQuestionId), kind, finishedAt, examAt, nowUtc);
            // To-be T24: lần sai này là lần sai gần nhất của thẻ → nhớ hiểu sai của phương án đã chọn (không có thì xóa)
            if (outcome.ScoreFraction < 1 && card.LastWrongAtUtc is { } lastWrong && DateTime.SpecifyKind(lastWrong, DateTimeKind.Utc) == finishedAt)
                card.LastMisconceptionId = MisconceptionReport.FirstPicked(selectedOf.GetValueOrDefault(outcome.SourceQuestionId) ?? [], misconceptionOf);
        }
        db.ReviewCardSources.Add(new ReviewCardSource { UserId = userId, SourceKind = kind, SourceId = sourceId, AppliedAtUtc = nowUtc });
        return true;
    }

    /// <summary>Ghi một lần ôn (FSRS + sổ lỗi) lên thẻ. Hàm thuần trên entity — dùng chung cho áp nguồn và smoke.</summary>
    public static void Review(ReviewCard card, decimal fraction, byte? confidence, int? timeMs, double? medianMs,
        string kind, DateTime atUtc, DateTime? examAtUtc, DateTime nowUtc)
    {
        var rating = ReviewRules.Rating(fraction, confidence, ReviewRules.IsSlow(timeMs, medianMs));
        var result = Fsrs.Review(new FsrsState(card.Stability, card.Difficulty,
            card.LastReviewAtUtc is { } l ? DateTime.SpecifyKind(l, DateTimeKind.Utc) : null, card.Reps, card.Lapses), rating, atUtc, examAtUtc);
        card.Stability = result.State.Stability; card.Difficulty = result.State.Difficulty;
        card.LastReviewAtUtc = result.State.LastReviewAtUtc; card.Reps = result.State.Reps; card.Lapses = result.State.Lapses;
        card.DueAtUtc = result.DueAtUtc;
        var next = ReviewRules.Apply(ToNotebook(card), fraction, confidence, kind, atUtc);
        FromNotebook(card, next);
        card.UpdatedAtUtc = nowUtc;
    }

    public static NotebookState ToNotebook(ReviewCard c) => new(c.InNotebook, c.Origin, c.ReasonCode, c.CorrectStreak,
        Utc(c.LastCorrectAtUtc), c.WrongCount, Utc(c.LastWrongAtUtc), c.LastWrongSourceKind, Utc(c.ResolvedAtUtc));

    public static void FromNotebook(ReviewCard c, NotebookState s)
    {
        c.InNotebook = s.InNotebook; c.Origin = s.Origin; c.ReasonCode = s.ReasonCode; c.CorrectStreak = s.CorrectStreak;
        c.LastCorrectAtUtc = s.LastCorrectAtUtc; c.WrongCount = s.WrongCount; c.LastWrongAtUtc = s.LastWrongAtUtc;
        c.LastWrongSourceKind = s.LastWrongSourceKind; c.ResolvedAtUtc = s.ResolvedAtUtc;
    }

    private static DateTime? Utc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;

    /// <summary>Trung vị thời gian làm câu (500 lượt có thời gian gần nhất, mọi học viên); thiếu mẫu → không có.</summary>
    private static async Task<Dictionary<int, double>> MediansAsync(ProjectDACNDbContext db, IReadOnlyList<int> ids, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(ids);
        var rows = await db.Database.SqlQuery<TimeRow>($"""
            SELECT x.SourceQuestionId, x.TimeOnQuestionMs AS TimeMs FROM (
                SELECT o.SourceQuestionId, o.TimeOnQuestionMs,
                    ROW_NUMBER() OVER (PARTITION BY o.SourceQuestionId ORDER BY o.FinishedAtUtc DESC) AS rn
                FROM dbo.QuestionOutcomes o
                WHERE o.TimeOnQuestionMs IS NOT NULL AND o.SourceQuestionId IN (SELECT CAST([value] AS int) FROM OPENJSON({json}))
            ) x WHERE x.rn <= {TimedSampleLimit}
            """).ToListAsync(ct);
        return rows.GroupBy(x => x.SourceQuestionId)
            .Select(g => (g.Key, Median: ReviewRules.Median(g.Select(x => x.TimeMs))))
            .Where(x => x.Median != null).ToDictionary(x => x.Key, x => x.Median!.Value);
    }

    /// <summary>Giờ bắt đầu (UTC) lịch thi sắp tới gần nhất của môn trong các lớp đang hoạt động mà học viên đã được duyệt.</summary>
    public static async Task<DateTime?> NextExamAsync(ProjectDACNDbContext db, Guid userId, int subjectId, DateTime nowUtc, CancellationToken ct = default)
    {
        var start = await db.ExamSchedules.AsNoTracking()
            .Where(s => s.IsTimeUtc && s.StartTime > nowUtc && db.Exams.Any(e => e.Id == s.ExamId && e.SubjectId == subjectId) &&
                db.ClassExamSchedules.Any(link => link.ExamScheduleId == s.Id && link.Class.Status == 1 &&
                    link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)))
            .OrderBy(s => s.StartTime).Select(s => (DateTime?)s.StartTime).FirstOrDefaultAsync(ct);
        return start.HasValue ? DateTime.SpecifyKind(start.Value, DateTimeKind.Utc) : null;
    }

    private sealed record Pending(string Kind, Guid Id, DateTime At);

    /// <summary>
    /// Q23-2/3 (a): áp các nguồn chưa áp trong <see cref="HistoryDays"/> ngày — phiên luyện tập/thi thử/ôn đã chốt và lượt thi
    /// đã thỏa điều kiện xem lại (như phân tích học viên T11) — theo thứ tự thời gian, tối đa <see cref="MaxSourcesPerSync"/>.
    /// Không SaveChanges. Trả số nguồn đã áp.
    /// </summary>
    public static async Task<int> SyncAsync(ProjectDACNDbContext db, Guid userId, DateTime nowUtc, CancellationToken ct = default)
    {
        var since = nowUtc.AddDays(-HistoryDays);
        var practices = await db.PracticeSessions.AsNoTracking()
            .Where(p => p.UserId == userId && p.State == "finished" && p.FinishedAtUtc != null && p.FinishedAtUtc >= since &&
                !db.ReviewCardSources.Any(s => s.UserId == userId && s.SourceKind == p.Kind && s.SourceId == p.Id))
            .OrderBy(p => p.FinishedAtUtc).Take(MaxSourcesPerSync)
            .Select(p => new Pending(p.Kind, p.Id, p.FinishedAtUtc!.Value)).ToListAsync(ct);
        var exams = await db.ExamAttempts.AsNoTracking()
            .Where(a => a.UserId == userId && a.AllowViewResult && a.Submission != null && a.Submission.VoidedAtUtc == null &&
                a.Submission.SubmittedAtUtc >= since &&
                db.ExamSchedules.Any(s => s.Id == a.ExamScheduleId && s.IsTimeUtc && s.EndTime <= nowUtc) &&
                // To-be T26: không còn lượt được gia hạn đang làm sau giờ đóng lịch
                !db.ExamAttempts.Any(o => o.ExamScheduleId == a.ExamScheduleId && o.State == "inProgress" && o.DeadlineUtc > nowUtc) &&
                db.ClassExamSchedules.Any(link => link.ExamScheduleId == a.ExamScheduleId && link.Class.Status == 1 &&
                    link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)) &&
                !db.ReviewCardSources.Any(s => s.UserId == userId && s.SourceKind == "exam" && s.SourceId == a.Id))
            .OrderBy(a => a.Submission!.SubmittedAtUtc).Take(MaxSourcesPerSync)
            .Select(a => new Pending("exam", a.Id, a.Submission!.SubmittedAtUtc)).ToListAsync(ct);
        var applied = 0;
        foreach (var source in practices.Concat(exams).OrderBy(x => x.At).ThenBy(x => x.Id).Take(MaxSourcesPerSync))
            if (await ApplySourceAsync(db, userId, source.Kind, source.Id, nowUtc, ct)) applied++;
        return applied;
    }
}
