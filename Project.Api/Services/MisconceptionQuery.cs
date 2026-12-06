using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Project.Application.Services;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

public sealed record MisconceptionOptionView(int QuestionId, string QuestionContent, bool QuestionHidden, int AnswerId, string AnswerContent, int Picks);
public sealed record MisconceptionStudentView(Guid UserId, string FullName, string UserName, int Picks);
public sealed record MisconceptionItemView(int Id, string Name, string? Description, string? ChapterName, bool Hidden,
    int StudentCount, int ExposedStudents, decimal Rate, int Picks, IReadOnlyList<MisconceptionOptionView> Options,
    IReadOnlyList<MisconceptionStudentView> Students);
public sealed record MisconceptionClassView(int ClassId, int? ScheduleId, DateTime ComputedAtUtc, int AttemptCount,
    IReadOnlyList<ItemAnalysisScheduleView> Schedules, IReadOnlyList<MisconceptionItemView> Items);

/// <summary>
/// To-be T24 (Q24-4 a): "Hiểu sai thường gặp" của một lớp — cùng tập lượt thi được tính của xếp hạng/báo cáo lớp (mỗi học viên một lượt
/// mỗi lịch), lọc một lịch nếu có scheduleId. Gom outcome (Id đáp án gốc đã chọn) với liên kết phương án → hiểu sai HIỆN TẠI.
/// Không trả đáp án đúng (chỉ phương án sai có liên kết).
/// </summary>
public sealed class MisconceptionQuery
{
    private readonly ProjectDACNDbContext _db;
    private readonly ClassRankingQuery _ranking;
    public MisconceptionQuery(ProjectDACNDbContext db, ClassRankingQuery ranking) { _db = db; _ranking = ranking; }

    public sealed record ClassLoad(MisconceptionClassView? View, string? Error);

    private sealed record Row(Guid UserId, int SourceQuestionId, string SelectedAnswerIdsJson);

    public async Task<ClassLoad> LoadClassAsync(int classId, int? scheduleId, CancellationToken ct = default, ClassRankingData? ranking = null)
    {
        var data = ranking ?? await _ranking.LoadAsync(classId, ct);
        if (data == null) return new(null, "CLASS_TOO_LARGE");
        var schedules = data.Schedules.Where(s => s.Counted)
            .Select(s => new ItemAnalysisScheduleView(s.Id, string.IsNullOrWhiteSpace(s.Title) ? s.ExamName : s.Title.Trim())).ToList();
        if (scheduleId != null && schedules.All(s => s.Id != scheduleId)) return new(null, "SCHEDULE_NOT_COUNTED");
        var counted = schedules.Select(s => s.Id).ToHashSet();
        var attempts = data.ChosenAttempts.Where(x => counted.Contains(x.Key.ScheduleId) && (scheduleId == null || x.Key.ScheduleId == scheduleId))
            .Select(x => x.Value).Distinct().ToList();
        var now = DateTime.UtcNow;
        if (attempts.Count == 0) return new(new MisconceptionClassView(classId, scheduleId, now, 0, schedules, []), null);

        var rows = await _db.QuestionOutcomes.AsNoTracking().Where(o => o.SourceKind == "exam" && attempts.Contains(o.SourceId))
            .Select(o => new Row(o.UserId, o.SourceQuestionId, o.SelectedAnswerIdsJson)).ToListAsync(ct);
        var questionIds = rows.Select(r => r.SourceQuestionId).Distinct().ToList();
        var links = await _db.AnswerMisconceptions.AsNoTracking().Where(l => questionIds.Contains(l.Answer.QuestionId) && !l.Answer.IsCorrect)
            .Select(l => new MisconceptionLink(l.AnswerId, l.Answer.QuestionId, l.MisconceptionId)).ToListAsync(ct);
        var stats = MisconceptionReport.Build(
            rows.Select(r => new MisconceptionAnswerRow(r.UserId, r.SourceQuestionId, JsonSerializer.Deserialize<int[]>(r.SelectedAnswerIdsJson) ?? [])),
            links);

        var misconceptionIds = stats.Select(x => x.MisconceptionId).ToList();
        var info = await _db.Misconceptions.AsNoTracking().Where(x => misconceptionIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.Description, x.Status, ChapterName = _db.Chapters.Where(c => c.Id == x.ChapterId).Select(c => c.Name).FirstOrDefault() })
            .ToDictionaryAsync(x => x.Id, ct);
        var optionIds = stats.SelectMany(x => x.Options.Select(o => o.AnswerId)).Distinct().ToList();
        var answerText = await _db.Answers.AsNoTracking().Where(a => optionIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Content }).ToDictionaryAsync(a => a.Id, a => a.Content, ct);
        var statQuestionIds = stats.SelectMany(x => x.QuestionIds).Distinct().ToList();
        var questions = await _db.Questions.AsNoTracking().Where(q => statQuestionIds.Contains(q.Id))
            .Select(q => new { q.Id, q.Content, q.Status }).ToDictionaryAsync(q => q.Id, ct);
        var members = data.Members.ToDictionary(m => m.UserId);

        var items = stats.Where(s => info.ContainsKey(s.MisconceptionId)).Select(s =>
        {
            var m = info[s.MisconceptionId];
            return new MisconceptionItemView(m.Id, m.Name, m.Description, m.ChapterName, m.Status != 1,
                s.StudentCount, s.ExposedStudents, s.Rate, s.Picks,
                s.Options.Select(o =>
                {
                    var q = questions.GetValueOrDefault(o.QuestionId);
                    return new MisconceptionOptionView(o.QuestionId, q == null ? "(câu đã xóa)" : ClassReportQuery.Shorten(q.Content),
                        q == null || q.Status != 1, o.AnswerId, ClassReportQuery.Shorten(answerText.GetValueOrDefault(o.AnswerId) ?? "(phương án đã xóa)"), o.Picks);
                }).ToList(),
                s.Students.Select(x =>
                {
                    var member = members.GetValueOrDefault(x.UserId);
                    return new MisconceptionStudentView(x.UserId, member?.FullName ?? "(không còn trong lớp)", member?.UserName ?? "", x.Picks);
                }).ToList());
        }).ToList();
        return new(new MisconceptionClassView(classId, scheduleId, now, attempts.Count, schedules, items), null);
    }
}
