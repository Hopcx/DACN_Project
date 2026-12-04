using Project.Api.Services;
using Project.Application.Services;

/// <summary>
/// T22: phân tích chất lượng câu hỏi (Q22-3: p + Wilson, point-biserial hiệu chỉnh, D, phương án nhiễu, cờ) và mức thành thạo
/// Beta có giảm trọng số dữ liệu cũ (Q22-5), thành thạo theo tag của báo cáo lớp, 2 sheet Excel mới. Không SQL/API.
/// </summary>
internal static class ItemAnalysisSmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("ITEM_ANALYSIS: " + message); }
    private static bool Near(double a, double b, double eps = 1e-3) => Math.Abs(a - b) < eps;

    public static void Run()
    {
        // ---- Hàm số học
        var (low, high) = ItemAnalysis.Wilson(0.5, 10);
        Check(low == 0.237m && high == 0.763m, $"Wilson(0.5, 10) = {low}–{high}");
        Check(ItemAnalysis.Wilson(1, 30).High == 1m && ItemAnalysis.Wilson(0, 30).Low == 0m, "Wilson stays in [0, 1].");
        Check(ItemAnalysis.Pearson([1, 2, 3, 4], [2, 4, 6, 8]) == 1m && ItemAnalysis.Pearson([1, 2, 3], [3, 2, 1]) == -1m, "Pearson ±1.");
        Check(ItemAnalysis.Pearson([1, 1, 1], [1, 2, 3]) == null && ItemAnalysis.Pearson([1, 2], [1, 2]) == null, "Pearson null (constant / < 3).");
        Check(Near(Mastery.RegularizedBeta(0.5, 2, 2), 0.5, 1e-9) && Near(Mastery.RegularizedBeta(0.3, 1, 1), 0.3, 1e-9), "I_x(a, b).");
        Check(Near(Mastery.BetaQuantile(0.025, 21, 1), Math.Pow(0.025, 1.0 / 21), 1e-6), "Beta quantile vs closed form.");
        Check(Near(Mastery.LogGamma(5), Math.Log(24), 1e-9) && Near(Mastery.LogGamma(0.5), Math.Log(Math.Sqrt(Math.PI)), 1e-9), "ln Γ.");

        // ---- Bộ dữ liệu: 40 lượt, năng lực k = 0..39; 3 câu neo (Q5–Q7) tạo điểm phần còn lại
        var options = new List<ItemOption>
        {
            new(1, 11, true), new(1, 12, false), new(1, 13, false),   // Q1 tốt; phương án 13 không ai chọn
            new(2, 21, true), new(2, 22, false),                      // Q2 nghi sai đáp án: chỉ nhóm yếu chọn 21
            new(3, 31, true), new(3, 32, false),                      // Q3 ai cũng đúng
            new(4, 41, true), new(4, 42, false),                      // Q4 không ai đúng
            new(9, 91, true), new(9, 92, true), new(9, 93, false),     // Q9 loại 3 (2 đáp án): nhóm giỏi chọn đủ 2 đáp án + 93 → 0 điểm
        };
        var responses = new List<ItemResponse>();
        for (var k = 0; k < 40; k++)
        {
            var a = new Guid(k + 1, (short)0, (short)0, new byte[8]);
            responses.Add(new(a, 1, k >= 20 ? 1 : 0, k >= 20 ? [11] : [12]));
            responses.Add(new(a, 2, k < 20 ? 1 : 0, k < 20 ? [21] : [22]));
            responses.Add(new(a, 3, 1, [31]));
            responses.Add(new(a, 4, 0, [42]));
            responses.Add(new(a, 5, k >= 10 ? 1 : 0, []));
            responses.Add(new(a, 6, k >= 20 ? 1 : 0, []));
            responses.Add(new(a, 7, k >= 30 ? 1 : 0, []));
            responses.Add(new(a, 8, 0.5m, [], k % 2 == 0 ? "x = 2" : "x = 3"));   // câu điền ngắn, đúng một phần
            responses.Add(new(a, 9, 0, k >= 20 ? [91, 92, 93] : [91]));
        }
        responses.Add(responses[0]);   // dòng trùng: chỉ tính một lần
        var stats = ItemAnalysis.Build(responses, options, new ItemAnalysisOptions()).ToDictionary(x => x.QuestionId);
        Check(stats.Count == 9 && stats.Values.All(x => x.Answers == 40 && !x.LowData && x.GroupSize == 11), "9 items × 40 answers, group 27% = 11.");
        // Review T22 (2): câu nhiều đáp án — nhóm trên chọn phương án sai 93 (100%) nhưng cũng chọn đủ cả 2 đáp án (100%) → KHÔNG nghi sai đáp án
        Check(stats[9].Flags.SequenceEqual([ItemAnalysis.TooHard]) && stats[9].Distractors.Single().UpperRate == 100m, "Q9 multi-key: " + string.Join(",", stats[9].Flags));

        var q1 = stats[1];
        // Điểm phần còn lại hòa nhau ở k = 10..29 (hòa theo AttemptId) nên nhóm trên có 1 lượt k = 10
        Check(q1.P == 0.5m && q1.Discrimination > 0.5m && q1.IndexD > 0.8m && q1.KeyUpperRate > 90m && q1.KeyLowerRate < 10m,
            $"Q1 discriminates: p {q1.P}, r {q1.Discrimination}, D {q1.IndexD}");
        Check(q1.Distractors.Select(d => d.AnswerId).SequenceEqual([12, 13]), "Q1 distractors exclude the key.");
        var d12 = q1.Distractors[0]; var d13 = q1.Distractors[1];
        Check(d12.Rate == 50m && d12.UpperRate < 10m && d12.LowerRate > 90m && !d12.Ineffective, "Q1 distractor 12 by group.");
        Check(d13.Count == 0 && d13.Ineffective, "Q1 distractor 13 ineffective.");
        Check(q1.Flags.SequenceEqual([ItemAnalysis.IneffectiveDistractor]), "Q1 flags: " + string.Join(",", q1.Flags));

        var q2 = stats[2];
        Check(q2.Discrimination < 0m && q2.Flags.Contains(ItemAnalysis.SuspectKey) && q2.Flags.Contains(ItemAnalysis.WeakDiscrimination),
            "Q2 negative r → suspectKey + weakDiscrimination: " + string.Join(",", q2.Flags));
        Check(q2.Distractors.Single().UpperRate == 100m && q2.KeyUpperRate == 0m, "Q2 upper group picks the distractor.");
        Check(stats[3].P == 1m && stats[3].Discrimination == null && stats[3].Flags.SequenceEqual([ItemAnalysis.TooEasy, ItemAnalysis.IneffectiveDistractor]), "Q3 too easy (distractor 32 unused), r null.");
        Check(stats[4].P == 0m && stats[4].Flags.Contains(ItemAnalysis.TooHard), "Q4 too hard.");
        var q8 = stats[8];
        Check(q8.P == 0.5m && q8.Distractors.Count == 0 && q8.WrongTexts.Count == 2 && q8.WrongTexts[0].Text == "x = 2" && q8.WrongTexts[0].Rate == 50m,
            "Q8 short answer: partial p, wrong texts.");
        var ordered = ItemAnalysis.Build(responses, options, new ItemAnalysisOptions());
        // Q4 (không ai đúng, nhóm trên chọn phương án 42) cũng là "nghi sai đáp án"; cùng số cờ với Q2 → p thấp hơn trước
        Check(stats[4].Flags.Contains(ItemAnalysis.SuspectKey) && ordered[0].QuestionId == 4 && ordered[1].QuestionId == 2, "suspectKey sorted first.");

        // Ít dữ liệu: 10 lượt → lowData, không có cờ độ phân biệt / phương án không hiệu quả; cờ độ khó vẫn có (≥ MinAnswers)
        var few = ItemAnalysis.Build(responses.Where(r => r.AttemptId.ToByteArray()[0] <= 10).ToList(), options, new ItemAnalysisOptions())
            .ToDictionary(x => x.QuestionId);
        Check(few[1].Answers == 10 && few[1].LowData && few[1].Flags.SequenceEqual([ItemAnalysis.TooHard, ItemAnalysis.LowData]) && few[1].Distractors.All(d => !d.Ineffective), "Low data Q1: " + string.Join(",", few[1].Flags));
        Check(few[4].Flags.Contains(ItemAnalysis.TooHard) && few[2].Flags.Contains(ItemAnalysis.TooEasy), "Difficulty flags at ≥ MinAnswers.");
        Check(ItemAnalysis.Build([], options, new ItemAnalysisOptions()).Count == 0, "No responses → no items.");

        // Cấu hình sai bị chặn khi khởi động
        foreach (var bad in new[] { new ItemAnalysisOptions(TooHardBelow: 0.95m), new ItemAnalysisOptions(MinDiscrimination: 2), new ItemAnalysisOptions(CacheSeconds: -1) })
        {
            var thrown = false;
            try { bad.Validate(); } catch (InvalidOperationException) { thrown = true; }
            Check(thrown, "invalid ItemAnalysis options rejected");
        }

        // ---- Mức thành thạo (Q22-5)
        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var t = new AnalysisThresholds();
        var m = new MasteryOptions();
        var none = Mastery.Estimate([], now, m, t);
        Check(none.Mean == 50m && none.Low == 2.5m && none.High == 97.5m && none.Level == AnalysisRules.Insufficient && none.Uncertain, "Prior Beta(1,1).");
        var strong = Mastery.Estimate(Enumerable.Repeat(new MasteryEvidence(1, now), 20), now, m, t);
        Check(strong.Mean == 95.5m && strong.Low == 83.9m && strong.High == 99.9m && strong.EffectiveN == 20m && strong.Level == AnalysisRules.Good && !strong.Uncertain,
            $"20 correct: {strong}");
        var old = Mastery.Estimate(Enumerable.Repeat(new MasteryEvidence(1, now.AddDays(-30)), 10), now, m, t);
        Check(old.EffectiveN == 5m && old.Mean == 85.7m && old.Level == AnalysisRules.Good, $"Half-life 30 days halves the weight: {old}");
        var older = Mastery.Estimate(Enumerable.Repeat(new MasteryEvidence(1, now.AddDays(-60)), 10), now, m, t);
        // Review T22 (1): mức xét theo số câu thật (10 ≥ 5) — dữ liệu cũ chỉ làm khoảng rộng ra và gắn "chưa chắc chắn"
        Check(older.EffectiveN == 2.5m && older.Level == AnalysisRules.Fair && older.Uncertain, $"60 days → effective 2.5, still classified, uncertain: {older}");
        Check(Mastery.Level(Enumerable.Repeat(new MasteryEvidence(1, now.AddDays(-60)), 10), now, m, t) == older.Level &&
            Mastery.Level(Enumerable.Repeat(new MasteryEvidence(1, now), 4), now, m, t) == AnalysisRules.Insufficient, "Level-only path matches Estimate.");
        var half = Mastery.Estimate(Enumerable.Repeat(new MasteryEvidence(0.5m, now), 10), now, m, t);
        Check(half.Mean == 50m && half.Level == AnalysisRules.NeedsImprovement && half.Uncertain, $"Partial credit counts half; wide interval: {half}");
        var weak = Mastery.Estimate(Enumerable.Repeat(new MasteryEvidence(0, now), 30), now, m, t);
        Check(weak.Level == AnalysisRules.Weak && !weak.Uncertain && weak.High < 15m, $"30 wrong: {weak}");
        var future = Mastery.Estimate([new MasteryEvidence(1, now.AddDays(1))], now, m, t);
        Check(future.EffectiveN == 1m, "Future timestamps weigh 1 (no amplification).");
        foreach (var bad in new[] { new MasteryOptions(HalfLifeDays: 0), new MasteryOptions(UncertainWidth: 0) })
        {
            var thrown = false;
            try { bad.Validate(); } catch (InvalidOperationException) { thrown = true; }
            Check(thrown, "invalid Mastery options rejected");
        }

        // ---- Thành thạo theo tag trong báo cáo lớp
        Guid u1 = Guid.Parse("00000000-0000-0000-0000-000000000001"), u2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var outcomes = new List<ReportOutcome>();
        for (var i = 0; i < 8; i++)
        {
            outcomes.Add(new ReportOutcome(u1, 100 + i, null, true, [], TagIds: [7, 7], FinishedAtUtc: now, ScoreFraction: 1));
            outcomes.Add(new ReportOutcome(u2, 100 + i, null, false, [], TagIds: [7, 9], FinishedAtUtc: now, ScoreFraction: 0));
        }
        outcomes.Add(new ReportOutcome(u1, 200, null, true, [], FinishedAtUtc: now));   // không tag
        var tags = ClassReport.BuildTags(outcomes, t, m, now);
        Check(tags.Count == 2 && tags[0].TagId == 7 && tags[0].Answers == 16 && tags[0].StudentCount == 2, "Tag 7: duplicate tag ids counted once.");
        Check(tags[0].Mastery.Mean == 50m && tags[0].WeakStudents.SequenceEqual([u2]), "Tag 7 pooled mastery; u2 weak.");
        Check(tags[1].TagId == 9 && tags[1].Mastery.Level == AnalysisRules.Weak && tags[1].WeakStudents.SequenceEqual([u2]), "Tag 9.");
        // Review T22 (1): cùng dữ liệu nhưng xem sau 90 ngày — tuổi tính theo lần làm bài mới nhất của lớp nên u2 vẫn "Yếu"
        var later = ClassReport.BuildTags(outcomes, t, m, now.AddDays(90));
        Check(later[0].WeakStudents.SequenceEqual([u2]) && later[0].Mastery.EffectiveN == 16m, "Old class data keeps weak students.");

        // ---- Excel: 2 sheet mới đặt cuối, nhãn tiếng Việt
        Check(ClassReportExport.FlagLabel(ItemAnalysis.SuspectKey) == "Có thể sai đáp án" && ClassReportExport.LevelLabel(AnalysisRules.Fair) == "Khá",
            "Vietnamese labels.");
        Console.WriteLine("ITEM_ANALYSIS_WILSON_POINT_BISERIAL_D_DISTRACTORS_FLAGS_MASTERY_BETA_DECAY_TAGS=PASS (isolated; no SQL/API)");
    }
}
