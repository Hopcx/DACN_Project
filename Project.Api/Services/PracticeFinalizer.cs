using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Domain.ValueObjects;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

/// <summary>
/// To-be T5/T9: chốt phiên luyện tập/thi thử — dùng chung cho API (nộp, chốt lười khi quá hạn) và worker nền.
/// Người gọi phải đang trong transaction và giữ app lock của học viên (<see cref="LockAsync"/>). Idempotent:
/// phiên đã chốt không bị chấm lại.
/// </summary>
public sealed class PracticeFinalizer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ProjectDACNDbContext _db;
    public PracticeFinalizer(ProjectDACNDbContext db) => _db = db;

    /// <summary>App lock theo học viên (tuần tự hóa mọi thao tác ghi phiên của một người, kể cả worker).</summary>
    public static async Task LockAsync(ProjectDACNDbContext db, Guid userId)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Practice lock requires a transaction.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {"DACN:practice:" + userId.ToString("N")},
                @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000;
            IF @result < 0 THROW 51010, 'Unable to acquire practice lock', 1;
            """);
    }

    /// <summary>
    /// Chấm theo nháp đã lưu, đóng phiên và thêm kết quả từng câu (T11). Không SaveChanges.
    /// T21 (QT21-6): CorrectCount = số câu đúng hoàn toàn; Score = tổng tỉ lệ điểm (mỗi câu luyện tập 1 điểm, chấm theo snapshot).
    /// </summary>
    public static async Task ScoreAsync(ProjectDACNDbContext db, PracticeSession row, DateTime finishedAtUtc)
    {
        if (row.State != "inProgress") return;
        var snapshot = JsonSerializer.Deserialize<AttemptSnapshot>(row.SnapshotJson, Json)!;
        var draft = JsonSerializer.Deserialize<List<AttemptAnswerDto>>(row.DraftJson, Json)!;
        var answers = AttemptSnapshotFactory.ValidateDraft(snapshot, draft).ToDictionary(x => x.QuestionId);
        row.CorrectCount = snapshot.Questions.Count(q => AnswerGrading.IsCorrect(q, answers[q.Id]));
        row.Score = AttemptScoring.Calculate(snapshot, draft, 0).StoredTotal;
        // To-be T23 (Q23-8 a): điểm CBM (LAPT) — độ chắc chắn đọc từ nháp đã lưu, cùng tỉ lệ điểm với điểm thường
        if (PracticeSnapshotFactory.IsCbm(row.CriteriaJson))
        {
            var partial = ScoringPolicies.IsPartial(snapshot);
            var confidence = draft.GroupBy(x => x.QuestionId).ToDictionary(g => g.Key, g => g.First().Confidence);
            row.CbmScore = snapshot.Questions.Sum(q => ReviewRules.CbmMark(AnswerGrading.ScoreFraction(q, answers[q.Id], partial),
                AnswerGrading.IsAnswered(q, answers[q.Id]), confidence.GetValueOrDefault(q.Id)));
        }
        row.State = "finished";
        row.FinishedAtUtc = finishedAtUtc;
        row.Revision++;
        await QuestionOutcomeWriter.AddForPracticeAsync(db, row);
        // To-be T23 (Q23-1 a): áp vào thẻ ôn + sổ lỗi sai trong cùng transaction
        await ReviewCardWriter.ApplySourceAsync(db, row.UserId, row.Kind, row.Id, DateTime.UtcNow);
    }

    /// <summary>Thi thử quá hạn + ân hạn: chốt bằng nháp đã lưu, FinishedAtUtc = hạn nộp. Trả true nếu vừa chốt.</summary>
    public async Task<bool> FinalizeIfExpiredAsync(PracticeSession row, DateTime nowUtc)
    {
        if (row.State != "inProgress" || !PracticeTiming.IsExpired(row.DeadlineUtc, nowUtc)) return false;
        await ScoreAsync(_db, row, row.DeadlineUtc!.Value);
        await _db.SaveChangesAsync();
        return true;
    }
}
