using Project.Application.DTOs.AttemptDTO;
using Project.Domain.ValueObjects;

namespace Project.Application.Services;

/// <summary>Kết quả một câu của một lượt/phiên đã chốt (To-be T11).</summary>
public sealed record QuestionOutcomeResult(Guid SnapshotQuestionId, int SourceQuestionId, int? ChapterId,
    IReadOnlyList<int> TagIds, bool IsCorrect, bool IsAnswered, IReadOnlyList<int> SelectedSourceAnswerIds, bool FromSnapshot, string? AnswerText = null,
    decimal ScoreFraction = 0m, int? TimeMs = null,   // T21: tỉ lệ điểm theo cách chấm của snapshot; thời gian làm câu
    int? Confidence = null);   // T23: độ chắc chắn 1–3 (chỉ khi nháp có — phiên CBM)

/// <summary>
/// To-be T11 (Q13, QT11-2): đúng/sai từng câu theo đúng quy tắc của <see cref="AttemptScoring"/> (T21: IsCorrect = đúng hoàn toàn,
/// ScoreFraction theo cách chấm của snapshot;
/// bỏ trống = sai) để phân tích luôn khớp điểm. Đáp án đã chọn lưu theo Id đáp án gốc (T12 thống kê đáp án nhiễu).
/// Snapshot v1/v2 không có chương/tag: dùng <paramref name="currentClassification"/> (ngân hàng lúc bù) nếu có.
/// </summary>
public static class QuestionOutcomeRules
{
    public static IReadOnlyList<QuestionOutcomeResult> Evaluate(AttemptSnapshot snapshot, IReadOnlyList<AttemptAnswerDto> savedAnswers,
        IReadOnlyDictionary<int, (int? ChapterId, IReadOnlyList<int> TagIds)>? currentClassification = null)
    {
        var answers = AttemptSnapshotFactory.ValidateDraft(snapshot, savedAnswers).ToDictionary(x => x.QuestionId);
        // T23: độ chắc chắn đọc từ nháp đã lưu (nháp phiên không bật CBM không bao giờ có giá trị này)
        var confidence = savedAnswers.Where(x => x.Confidence is >= 1 and <= 3).GroupBy(x => x.QuestionId).ToDictionary(g => g.Key, g => g.First().Confidence);
        var fromSnapshot = snapshot.Version >= 3;
        var partial = ScoringPolicies.IsPartial(snapshot);   // T21
        return snapshot.Questions.Select(question =>
        {
            var answer = answers[question.Id];
            var selected = answer.SelectedAnswerIds;
            // T16: cùng hàm với điểm; câu điền ngắn lưu bài làm đã chuẩn hóa (báo cáo "câu trả lời sai phổ biến")
            var isAnswered = AnswerGrading.IsAnswered(question, answer);
            var isCorrect = AnswerGrading.IsCorrect(question, answer);
            var fraction = AnswerGrading.ScoreFraction(question, answer, partial);   // T21: cùng quy tắc với điểm
            var answerText = AnswerGrading.IsShortAnswer(question) && isAnswered ? ShortAnswerMatcher.StatsKey(question.ShortAnswer, answer.Text) : null;
            var bySnapshotId = question.Options.ToDictionary(x => x.Id, x => x.SourceAnswerId);
            var selectedSource = selected.Where(bySnapshotId.ContainsKey).Select(x => bySnapshotId[x]).Distinct().OrderBy(x => x).ToArray();
            int? chapterId; IReadOnlyList<int> tagIds;
            if (fromSnapshot) { chapterId = question.ChapterId; tagIds = question.TagIds ?? []; }
            else if (currentClassification != null && currentClassification.TryGetValue(question.SourceQuestionId, out var current))
            { chapterId = current.ChapterId; tagIds = current.TagIds; }
            else { chapterId = null; tagIds = []; }
            return new QuestionOutcomeResult(question.Id, question.SourceQuestionId, chapterId,
                tagIds.Distinct().OrderBy(x => x).ToArray(), isCorrect, isAnswered, selectedSource, fromSnapshot, answerText,
                fraction, answer.TimeMs, isAnswered ? confidence.GetValueOrDefault(question.Id) : null);
        }).ToList();
    }
}
