using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Api.Services;
using Project.Application.Common;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Domain.ValueObjects;
using Project.Infrastructure.Persistence;

namespace Project.Api.Controllers;

public sealed record NotebookUpdateRequest(string? ReasonCode, string? Note);
// SourceKind: "exam" (QuestionId = câu trong snapshot lượt thi) hoặc "practice" (phiên luyện tập/thi thử/ôn tập)
public sealed record NotebookAddRequest(string? SourceKind, Guid SourceId, Guid QuestionId);

/// <summary>
/// To-be T23: "Ôn tập hôm nay" và "Sổ lỗi sai" của học viên. Mọi request đọc đều áp trước các nguồn chưa áp
/// (bài thi đã được xem lại, lịch sử 90 ngày — Q23-2/3 a) trong app lock của học viên. Chỉ hiện môn học viên còn được luyện
/// và câu còn hoạt động trong ngân hàng. Đáp án/lời giải chỉ trả cho câu đã có thẻ của chính học viên (đã xem lại được).
/// </summary>
[ApiController]
[Authorize(Policy = "Student")]
[Route("web/student/review")]
public class ReviewController : ControllerBase
{
    private const int ForecastDays = 7;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ProjectDACNDbContext _db;
    private readonly MediaSettings _media;
    public ReviewController(ProjectDACNDbContext db, MediaSettings media) { _db = db; _media = media; }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private static DateTime? Utc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;

    private IQueryable<Subject> AllowedSubjects(Guid userId) => _db.Subjects.Where(subject => subject.Status == 1 &&
        _db.Classes.Any(c => c.Status == 1 && c.SubjectId == subject.Id &&
            c.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)));

    // Thẻ của học viên ở môn còn được luyện, câu còn hoạt động cùng môn
    private IQueryable<ReviewCard> VisibleCards(Guid userId) => _db.ReviewCards.Where(c => c.UserId == userId &&
        AllowedSubjects(userId).Any(s => s.Id == c.SubjectId) &&
        _db.Questions.Any(q => q.Id == c.SourceQuestionId && q.SubjectId == c.SubjectId && q.Status == 1));

    // Review T23: thẻ chọn được vào phiên ôn (đếm đến hạn/ôn trước/dự báo khớp với POST practice/review)
    private IQueryable<ReviewCard> SelectableCards(Guid userId) => ReviewCardWriter.Selectable(_db, VisibleCards(userId));

    private async Task SyncAsync(Guid userId)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await PracticeFinalizer.LockAsync(_db, userId);
        if (await ReviewCardWriter.SyncAsync(_db, userId, DateTime.UtcNow) > 0) await _db.SaveChangesAsync();
        await tx.CommitAsync();
        _db.ChangeTracker.Clear();
    }

    /// <summary>Tổng quan theo môn: số thẻ đến hạn hôm nay, số câu trong sổ, lịch thi gần nhất, dự báo 7 ngày.</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview()
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await SyncAsync(userId.Value);
        var now = DateTime.UtcNow;
        var endOfToday = ReviewRules.EndOfTodayUtc(now);
        var horizon = endOfToday.AddDays(ForecastDays - 1);
        var subjects = await AllowedSubjects(userId.Value).AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync();
        var cards = await SelectableCards(userId.Value).AsNoTracking()
            .GroupBy(c => c.SubjectId)
            .Select(g => new
            {
                SubjectId = g.Key, Total = g.Count(), Notebook = g.Count(c => c.InNotebook),
                Due = g.Count(c => c.DueAtUtc <= endOfToday), DueNotebook = g.Count(c => c.DueAtUtc <= endOfToday && c.InNotebook),
                Ahead = g.Count(c => c.DueAtUtc > endOfToday)
            }).ToDictionaryAsync(x => x.SubjectId);
        var upcoming = await SelectableCards(userId.Value).AsNoTracking().Where(c => c.DueAtUtc > endOfToday && c.DueAtUtc <= horizon)
            .Select(c => new { c.SubjectId, c.DueAtUtc }).ToListAsync();
        var result = new List<object>();
        foreach (var subject in subjects)
        {
            var stats = cards.GetValueOrDefault(subject.Id);
            var exam = await ReviewCardWriter.NextExamAsync(_db, userId.Value, subject.Id, now);
            // Dự báo: ngày 0 = hôm nay (mọi thẻ đến hạn), ngày i = thẻ có hạn trong ngày thứ i (giờ VN)
            var forecast = Enumerable.Range(0, ForecastDays).Select(day => day == 0 ? stats?.Due ?? 0
                : upcoming.Count(c => c.SubjectId == subject.Id && c.DueAtUtc > endOfToday.AddDays(day - 1) && c.DueAtUtc <= endOfToday.AddDays(day))).ToList();
            result.Add(new
            {
                id = subject.Id, name = subject.Name, cardCount = stats?.Total ?? 0, notebookCount = stats?.Notebook ?? 0,
                dueCount = stats?.Due ?? 0, dueNotebookCount = stats?.DueNotebook ?? 0, aheadCount = stats?.Ahead ?? 0,
                nextExamAtUtc = exam, forecast
            });
        }
        return Ok(ApiResponse<object>.Ok(new
        {
            serverNow = now, endOfTodayUtc = endOfToday, sessionCards = PracticeSnapshotFactory.ReviewCards,
            reasons = ReviewRules.Reasons, subjects = result
        }));
    }

    /// <summary>Sổ lỗi sai: câu đang trong sổ, lọc theo môn/chương/lý do/nguồn ("exam" hoặc "practice" = luyện tập, thi thử, ôn tập).</summary>
    [HttpGet("notebook")]
    public async Task<IActionResult> Notebook([FromQuery] int? subjectId, [FromQuery] int? chapterId, [FromQuery] string? reason,
        [FromQuery] string? source, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        if (page < 1 || pageSize is < 1 or > 50) return BadRequest(ApiResponse<string>.Fail("Trang hoặc số dòng không hợp lệ."));
        if (reason != null && reason != "none" && !ReviewRules.IsReason(reason)) return BadRequest(ApiResponse<string>.Fail("Lý do không hợp lệ."));
        if (source is not (null or "exam" or "practice")) return BadRequest(ApiResponse<string>.Fail("Nguồn chỉ nhận 'exam' hoặc 'practice'."));
        await SyncAsync(userId.Value);
        var query = VisibleCards(userId.Value).AsNoTracking().Where(c => c.InNotebook);
        if (subjectId != null) query = query.Where(c => c.SubjectId == subjectId);
        if (chapterId != null) query = query.Where(c => _db.Questions.Any(q => q.Id == c.SourceQuestionId && q.ChapterId == chapterId));
        if (reason == "none") query = query.Where(c => c.ReasonCode == null);
        else if (reason != null) query = query.Where(c => c.ReasonCode == reason);
        if (source == "exam") query = query.Where(c => c.LastWrongSourceKind == "exam");
        else if (source == "practice") query = query.Where(c => c.LastWrongSourceKind != null && c.LastWrongSourceKind != "exam");   // review T23: không lẫn câu tự thêm chưa sai lại
        var totalCount = await query.CountAsync();
        var rows = await query.OrderByDescending(c => c.LastWrongAtUtc ?? c.UpdatedAtUtc).ThenBy(c => c.SourceQuestionId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new
            {
                Card = c,
                Question = _db.Questions.Where(q => q.Id == c.SourceQuestionId)
                    .Select(q => new { q.Content, q.QuestionTypeId, q.ChapterId, ChapterName = q.Chapter != null ? q.Chapter.Name : null })
                    .FirstOrDefault(),
                SubjectName = _db.Subjects.Where(s => s.Id == c.SubjectId).Select(s => s.Name).FirstOrDefault(),
                // To-be T24: hiểu sai (đang hoạt động) của lần sai gần nhất
                MisconceptionName = _db.Misconceptions.Where(m => m.Id == c.LastMisconceptionId && m.Status == 1).Select(m => m.Name).FirstOrDefault()
            }).ToListAsync();
        var items = rows.Select(x => new
        {
            questionId = x.Card.SourceQuestionId, subjectId = x.Card.SubjectId, subjectName = x.SubjectName,
            content = x.Question?.Content, questionTypeId = x.Question?.QuestionTypeId,
            chapterId = x.Question?.ChapterId, chapterName = x.Question?.ChapterName,
            origin = x.Card.Origin, reasonCode = x.Card.ReasonCode, note = x.Card.Note,
            wrongCount = x.Card.WrongCount, lastWrongAtUtc = Utc(x.Card.LastWrongAtUtc), lastWrongSourceKind = x.Card.LastWrongSourceKind,
            correctStreak = x.Card.CorrectStreak, dueAtUtc = Utc(x.Card.DueAtUtc), reps = x.Card.Reps, lapses = x.Card.Lapses,
            // To-be T24 (Q24-6 a): gợi ý lý do "hiểu sai khái niệm" khi học viên chưa tự chọn lý do
            misconceptionName = x.MisconceptionName,
            suggestedReasonCode = x.Card.ReasonCode == null && x.MisconceptionName != null ? "misconception" : null
        }).ToList();
        // Bộ lọc chương: chương của các câu trong sổ (theo môn đang lọc)
        var chapterQuery = VisibleCards(userId.Value).AsNoTracking().Where(c => c.InNotebook);
        if (subjectId != null) chapterQuery = chapterQuery.Where(c => c.SubjectId == subjectId);
        var chapters = await _db.Chapters.AsNoTracking()
            .Where(ch => chapterQuery.Any(c => _db.Questions.Any(q => q.Id == c.SourceQuestionId && q.ChapterId == ch.Id)))
            .OrderBy(ch => ch.SortOrder).ThenBy(ch => ch.Name).Select(ch => new { id = ch.Id, subjectId = ch.SubjectId, name = ch.Name }).ToListAsync();
        return Ok(ApiResponse<object>.Ok(new { page, pageSize, totalCount, items, chapters, reasons = ReviewRules.Reasons, serverNow = DateTime.UtcNow }));
    }

    private async Task<ReviewCard?> CardAsync(Guid userId, int questionId) =>
        await VisibleCards(userId).FirstOrDefaultAsync(c => c.SourceQuestionId == questionId);

    /// <summary>Một câu trong sổ: nội dung, đáp án đúng và lời giải theo ngân hàng hiện tại, kèm trạng thái thẻ.</summary>
    [HttpGet("notebook/{questionId:int}")]
    public async Task<IActionResult> Detail(int questionId)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        var card = await VisibleCards(userId.Value).AsNoTracking().FirstOrDefaultAsync(c => c.SourceQuestionId == questionId);
        if (card == null) return NotFound(ApiResponse<string>.Fail("NOTEBOOK_ITEM_NOT_FOUND"));
        var question = await _db.Questions.AsNoTracking().Include(x => x.Answers).Include(x => x.QuestionTags)
            .Include(x => x.QuestionMedia).ThenInclude(x => x.Media).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == questionId);
        if (question == null || !PracticeSnapshotFactory.IsUsable(question, card.SubjectId))
            return NotFound(ApiResponse<string>.Fail("NOTEBOOK_ITEM_NOT_FOUND"));
        if (question.GroupId != null)
            question.Group = await _db.QuestionGroups.AsNoTracking().Include(x => x.Media).ThenInclude(x => x.Media)
                .FirstOrDefaultAsync(x => x.Id == question.GroupId);
        if (question.GroupId != null && question.Group == null) question.GroupId = null;
        var snapshot = PracticeSnapshotFactory.Create(card.SubjectId, [question]);
        var q = snapshot.Questions[0];
        var shortAnswer = AnswerGrading.IsShortAnswer(q);
        var mediaUrl = MediaUrlFactory.For(_media, userId.Value);
        var chapterName = question.ChapterId == null ? null
            : await _db.Chapters.Where(x => x.Id == question.ChapterId).Select(x => x.Name).FirstOrDefaultAsync();
        // To-be T24 (Q24-6 a): hiểu sai của lần sai gần nhất (chỉ hiểu sai đang hoạt động)
        var misconception = card.LastMisconceptionId == null ? null
            : await _db.Misconceptions.AsNoTracking().Where(x => x.Id == card.LastMisconceptionId && x.Status == 1)
                .Select(x => new { id = x.Id, name = x.Name, description = x.Description }).FirstOrDefaultAsync();
        return Ok(ApiResponse<object>.Ok(new
        {
            questionId, subjectId = card.SubjectId, chapterId = question.ChapterId, chapterName,
            question = new
            {
                id = q.Id, questionTypeId = q.QuestionTypeId, content = q.Content, groupId = q.GroupId,
                acceptedAnswers = shortAnswer ? AnswerGrading.AcceptedAnswers(q) : null,
                correctItems = AnswerGrading.CorrectItems(q), matches = AttemptSnapshotFactory.MatchesFor(q),
                // To-be T27: sổ lỗi sai là chỗ ôn lại (không có lựa chọn của lần làm) → hiện lời giải mọi phương án (ngân hàng hiện tại)
                options = q.Options.Where(_ => !shortAnswer).Select(option => new { id = option.Id, content = option.Content,
                    isCorrect = option.IsCorrect, matchId = option.MatchId, matchContent = option.MatchContent, explanation = option.Explanation }).ToList(),
                explanation = q.Explanation, media = AttemptSnapshotFactory.MediaFor(q, mediaUrl)
            },
            groups = AttemptSnapshotFactory.GroupsForStudent(snapshot, mediaUrl),
            card = new
            {
                inNotebook = card.InNotebook, origin = card.Origin, reasonCode = card.ReasonCode, note = card.Note,
                wrongCount = card.WrongCount, lastWrongAtUtc = Utc(card.LastWrongAtUtc), lastWrongSourceKind = card.LastWrongSourceKind,
                correctStreak = card.CorrectStreak, dueAtUtc = Utc(card.DueAtUtc), lastReviewAtUtc = Utc(card.LastReviewAtUtc),
                reps = card.Reps, lapses = card.Lapses, stability = card.Stability, difficulty = card.Difficulty,
                lastMisconception = misconception,   // To-be T24
                suggestedReasonCode = card.ReasonCode == null && misconception != null ? "misconception" : null
            }
        }));
    }

    /// <summary>Sửa lý do (null = bỏ) và ghi chú (≤ 200 ký tự, rỗng = bỏ) của câu trong sổ.</summary>
    [HttpPut("notebook/{questionId:int}")]
    public async Task<IActionResult> Update(int questionId, [FromBody] NotebookUpdateRequest request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        var reason = string.IsNullOrWhiteSpace(request.ReasonCode) ? null : request.ReasonCode.Trim();
        if (reason != null && !ReviewRules.IsReason(reason)) return BadRequest(ApiResponse<string>.Fail("Lý do không hợp lệ."));
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > ReviewRules.MaxNoteLength })
            return BadRequest(ApiResponse<string>.Fail($"Ghi chú tối đa {ReviewRules.MaxNoteLength} ký tự."));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await PracticeFinalizer.LockAsync(_db, userId.Value);
        var card = await CardAsync(userId.Value, questionId);
        if (card == null || !card.InNotebook) return NotFound(ApiResponse<string>.Fail("NOTEBOOK_ITEM_NOT_FOUND"));
        card.ReasonCode = reason; card.Note = note; card.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { questionId, reasonCode = reason, note }));
    }

    /// <summary>Bỏ câu khỏi sổ (thẻ vẫn còn để ôn).</summary>
    [HttpDelete("notebook/{questionId:int}")]
    public async Task<IActionResult> Remove(int questionId)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await PracticeFinalizer.LockAsync(_db, userId.Value);
        var card = await CardAsync(userId.Value, questionId);
        if (card == null) return NotFound(ApiResponse<string>.Fail("NOTEBOOK_ITEM_NOT_FOUND"));
        var now = DateTime.UtcNow;
        ReviewCardWriter.FromNotebook(card, ReviewRules.Remove(ReviewCardWriter.ToNotebook(card), now));
        card.UpdatedAtUtc = now;
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { questionId, inNotebook = false }));
    }

    /// <summary>
    /// "Thêm vào sổ" từ trang xem lại: câu (Guid trong snapshot) của phiên luyện tập đã chốt hoặc lượt thi đã được xem lại
    /// (không hủy, được xem kết quả, lịch đã kết thúc, còn là thành viên lớp). Chưa có thẻ → tạo thẻ mới đến hạn ngay.
    /// </summary>
    [HttpPost("notebook")]
    public async Task<IActionResult> Add([FromBody] NotebookAddRequest request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        var kind = ReviewFlagRules.NormalizeKind(request.SourceKind);
        if (kind == null || request.SourceId == Guid.Empty) return BadRequest(ApiResponse<string>.Fail("Nguồn không hợp lệ."));
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await PracticeFinalizer.LockAsync(_db, userId.Value);
        var now = DateTime.UtcNow;
        var source = kind == ReviewFlagRules.Exam
            ? await _db.ExamAttempts.AsNoTracking()
                .Where(a => a.Id == request.SourceId && a.UserId == userId && a.AllowViewResult && a.Submission != null &&
                    a.Submission.VoidedAtUtc == null &&
                    _db.ExamSchedules.Any(s => s.Id == a.ExamScheduleId && s.IsTimeUtc && s.EndTime <= now) &&
                    // To-be T26: không còn lượt được gia hạn đang làm sau giờ đóng lịch
                    !_db.ExamAttempts.Any(o => o.ExamScheduleId == a.ExamScheduleId && o.State == "inProgress" && o.DeadlineUtc > now) &&
                    _db.ClassExamSchedules.Any(link => link.ExamScheduleId == a.ExamScheduleId && link.Class.Status == 1 &&
                        link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)))
                .Select(a => new { a.SnapshotJson, SubjectId = _db.Exams.Where(e => e.Id == a.ExamId).Select(e => (int?)e.SubjectId).FirstOrDefault() })
                .FirstOrDefaultAsync()
            : await _db.PracticeSessions.AsNoTracking()
                .Where(p => p.Id == request.SourceId && p.UserId == userId && p.State == "finished")
                .Select(p => new { p.SnapshotJson, SubjectId = (int?)p.SubjectId }).FirstOrDefaultAsync();
        if (source?.SubjectId == null) return NotFound(ApiResponse<string>.Fail("NOTEBOOK_SOURCE_NOT_FOUND"));
        var snapshot = JsonSerializer.Deserialize<AttemptSnapshot>(source.SnapshotJson, Json)!;
        var question = snapshot.Questions.FirstOrDefault(x => x.Id == request.QuestionId);
        if (question == null) return BadRequest(ApiResponse<string>.Fail("NOTEBOOK_QUESTION_INVALID"));
        var subjectId = source.SubjectId.Value;
        if (!await AllowedSubjects(userId.Value).AnyAsync(s => s.Id == subjectId) ||
            !await _db.Questions.AnyAsync(q => q.Id == question.SourceQuestionId && q.SubjectId == subjectId && q.Status == 1))
            return Conflict(ApiResponse<string>.Fail("NOTEBOOK_QUESTION_UNAVAILABLE"));
        var card = await _db.ReviewCards.FirstOrDefaultAsync(c => c.UserId == userId && c.SourceQuestionId == question.SourceQuestionId);
        if (card == null)
        {
            card = new ReviewCard
            {
                UserId = userId.Value, SourceQuestionId = question.SourceQuestionId, SubjectId = subjectId,
                DueAtUtc = now, Origin = ReviewRules.OriginManual, CreatedAtUtc = now, UpdatedAtUtc = now
            };
            _db.ReviewCards.Add(card);
        }
        ReviewCardWriter.FromNotebook(card, ReviewRules.AddManually(ReviewCardWriter.ToNotebook(card), now));
        card.UpdatedAtUtc = now;
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { questionId = question.SourceQuestionId, inNotebook = true, origin = card.Origin }));
    }
}
