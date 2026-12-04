namespace Project.Application.Services;

/// <summary>Kết quả một câu trong lượt được tính của một học viên (To-be T12).</summary>
// To-be T16: AnswerText = bài làm câu điền ngắn đã chuẩn hóa (loại khác null).
// To-be T21: ScoreFraction = tỉ lệ điểm 0–1 (null → theo IsCorrect); TimeMs = thời gian làm câu (null = không có số liệu).
public sealed record ReportOutcome(Guid UserId, int SourceQuestionId, int? ChapterId, bool IsCorrect, IReadOnlyList<int> SelectedAnswerIds,
    string? AnswerText = null, decimal? ScoreFraction = null, int? TimeMs = null,
    // To-be T22: tag (snapshot) và thời điểm chốt — cho mức thành thạo theo tag
    IReadOnlyList<int>? TagIds = null, DateTime? FinishedAtUtc = null);

/// <summary>To-be T22 (Q22-5): mức thành thạo của lớp theo tag (gộp mọi câu của lớp) và học viên có mức "Yếu" ở tag.</summary>
public sealed record ReportTag(int TagId, int Answers, int StudentCount, MasteryEstimate Mastery, IReadOnlyList<Guid> WeakStudents);

public sealed record ReportChapter(int? ChapterId, int Total, int Correct, decimal? Rate, int StudentCount, IReadOnlyList<Guid> WeakStudents);

public sealed record ReportHardQuestion(int SourceQuestionId, int Answers, int Correct, decimal? Rate, int? DistractorAnswerId, int DistractorCount,
    int? ChapterId = null, string? WrongText = null,
    // To-be T21: điểm trung bình của câu (% , tính cả đúng một phần) và thời gian trung vị (ms) trên các lượt có số liệu
    decimal? AverageScore = null, int? MedianTimeMs = null);

public sealed record ClassReportResult(IReadOnlyList<ReportChapter> Chapters, IReadOnlyList<ReportHardQuestion> HardQuestions,
    int MaxAnswersPerQuestion, int QuestionCount);

/// <summary>
/// To-be T12 (Q13b): báo cáo lớp từ kết quả từng câu của các lượt được tính (QT12-1). Hàm thuần, không I/O.
/// - Theo chương: tỉ lệ đúng của lớp; học viên "Yếu" ở chương khi có ≥ MinQuestions câu và xếp loại Yếu (ngưỡng T11).
/// - Câu hay sai: tỉ lệ đúng (chưa làm tròn) &lt; HardBelow với ≥ HardMinAnswers lượt; đáp án nhiễu = đáp án sai được chọn
///   nhiều nhất trong các lượt sai (hòa: Id nhỏ hơn). Sắp tỉ lệ tăng dần, nhiều lượt trước; tối đa <see cref="MaxHardQuestions"/>.
/// <paramref name="correctAnswerIds"/>: Id đáp án đúng theo snapshot lúc thi (để loại khỏi đáp án nhiễu); không bao giờ trả ra ngoài.
/// "Lượt" gồm cả câu bỏ trống (tính là sai, như điểm).
/// </summary>
public static class ClassReport
{
    public const int MaxHardQuestions = 50;

    public static ClassReportResult Build(IReadOnlyList<ReportOutcome> outcomes, AnalysisThresholds t, IReadOnlySet<int> correctAnswerIds)
    {
        var chapters = outcomes.GroupBy(o => o.ChapterId)
            .Select(g =>
            {
                var weak = g.GroupBy(o => o.UserId)
                    .Where(u => AnalysisRules.Classify(u.Count(o => o.IsCorrect), u.Count(), t) == AnalysisRules.Weak)
                    .Select(u => u.Key).OrderBy(x => x).ToList();
                var correct = g.Count(o => o.IsCorrect);
                return new ReportChapter(g.Key, g.Count(), correct, AnalysisRules.Rate(correct, g.Count()),
                    g.Select(o => o.UserId).Distinct().Count(), weak);
            })
            .OrderBy(x => x.ChapterId == null).ThenBy(x => x.ChapterId).ToList();

        var byQuestion = outcomes.GroupBy(o => o.SourceQuestionId).ToList();
        var hard = byQuestion
            .Select(g => new { g.Key, Answers = g.Count(), Correct = g.Count(o => o.IsCorrect), Items = g })
            .Where(x => x.Answers >= t.HardMinAnswers && 100m * x.Correct / x.Answers < t.HardBelow)
            .Select(x =>
            {
                var distractor = x.Items.Where(o => !o.IsCorrect).SelectMany(o => o.SelectedAnswerIds.Distinct())
                    .Where(id => !correctAnswerIds.Contains(id))
                    .GroupBy(id => id).OrderByDescending(d => d.Count()).ThenBy(d => d.Key).FirstOrDefault();
                // Review T12: chương của câu theo kết quả (snapshot) — chương xuất hiện nhiều nhất, hòa thì Id nhỏ — khớp bảng "Theo chương"
                // T16: câu điền ngắn — câu trả lời sai (đã chuẩn hóa) phổ biến nhất thay cho đáp án nhiễu (hòa: thứ tự chữ)
                var wrongText = x.Items.Where(o => !o.IsCorrect && o.AnswerText != null).GroupBy(o => o.AnswerText!)
                    .OrderByDescending(d => d.Count()).ThenBy(d => d.Key, StringComparer.Ordinal).FirstOrDefault();
                var chapter = x.Items.GroupBy(o => o.ChapterId).OrderByDescending(c => c.Count()).ThenBy(c => c.Key ?? int.MaxValue).First().Key;
                return new ReportHardQuestion(x.Key, x.Answers, x.Correct, AnalysisRules.Rate(x.Correct, x.Answers),
                    distractor?.Key, distractor != null ? distractor.Count() : wrongText?.Count() ?? 0, chapter,
                    distractor == null ? wrongText?.Key : null,
                    AverageScore(x.Items), MedianTime(x.Items));
            })
            .OrderBy(x => (decimal)x.Correct / x.Answers).ThenByDescending(x => x.Answers).ThenBy(x => x.SourceQuestionId)
            .Take(MaxHardQuestions).ToList();
        return new ClassReportResult(chapters, hard, byQuestion.Count == 0 ? 0 : byQuestion.Max(g => g.Count()), byQuestion.Count);
    }

    /// <summary>To-be T22: thành thạo theo tag — Beta với giảm trọng số dữ liệu cũ (<see cref="Mastery"/>); sắp theo TagId.</summary>
    public static IReadOnlyList<ReportTag> BuildTags(IReadOnlyList<ReportOutcome> outcomes, AnalysisThresholds t, MasteryOptions m, DateTime nowUtc)
    {
        // Review T22 (1): báo cáo lớp là kết quả các lịch đã kết thúc — tuổi dữ liệu tính so với lần làm bài mới nhất của lớp,
        // không so với hôm nay (nếu không, học viên "Yếu" sẽ tự biến mất sau vài tuần dù không làm thêm bài nào).
        var reference = outcomes.Where(o => o.FinishedAtUtc != null).Select(o => o.FinishedAtUtc!.Value).DefaultIfEmpty(nowUtc).Max();
        if (reference > nowUtc) reference = nowUtc;
        static MasteryEvidence Evidence(ReportOutcome o, DateTime now) =>
            new(o.ScoreFraction ?? (o.IsCorrect ? 1m : 0m), o.FinishedAtUtc ?? now);
        return outcomes.SelectMany(o => (o.TagIds ?? []).Distinct().Select(tag => (Tag: tag, Outcome: o)))
            .GroupBy(x => x.Tag)
            .Select(g =>
            {
                var items = g.Select(x => x.Outcome).ToList();
                var weak = items.GroupBy(o => o.UserId)
                    .Where(u => Mastery.Level(u.Select(o => Evidence(o, reference)), reference, m, t) == AnalysisRules.Weak)
                    .Select(u => u.Key).OrderBy(x => x).ToList();
                return new ReportTag(g.Key, items.Count, items.Select(o => o.UserId).Distinct().Count(),
                    Mastery.Estimate(items.Select(o => Evidence(o, reference)), reference, m, t), weak);
            })
            .OrderBy(x => x.TagId).ToList();
    }

    // To-be T21: điểm trung bình (%), làm tròn 1 chữ số như tỉ lệ đúng; outcome cũ không có tỉ lệ thì theo IsCorrect
    public static decimal? AverageScore(IEnumerable<ReportOutcome> items)
    {
        var list = items.ToList();
        return list.Count == 0 ? null
            : decimal.Round(100m * list.Average(o => o.ScoreFraction ?? (o.IsCorrect ? 1m : 0m)), 1, MidpointRounding.ToEven);
    }

    // To-be T21: trung vị thời gian làm câu (ms); số chẵn → trung bình hai giá trị giữa; không có số liệu → null
    public static int? MedianTime(IEnumerable<ReportOutcome> items)
    {
        var times = items.Where(o => o.TimeMs.HasValue).Select(o => (long)o.TimeMs!.Value).OrderBy(x => x).ToArray();
        if (times.Length == 0) return null;
        var mid = times.Length / 2;
        return (int)(times.Length % 2 == 1 ? times[mid] : (times[mid - 1] + times[mid]) / 2);
    }
}
