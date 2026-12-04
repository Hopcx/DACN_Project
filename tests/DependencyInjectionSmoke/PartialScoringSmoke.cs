using System.Text.Json;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.ValueObjects;

/// <summary>
/// T21: chấm từng phần (QT21-2) theo cách chấm chụp trong snapshot v8, điểm tổng, kết quả từng câu (ScoreFraction, TimeMs),
/// kiểm tra từng câu trong luyện tập, và kẹp thời gian làm câu (QT21-5). Không SQL/API.
/// </summary>
internal static class PartialScoringSmoke
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("PARTIAL_SCORING: " + message); }

    private static AttemptQuestionSnapshot Statements(int count, double point, params bool[] truth) =>
        new(Guid.NewGuid(), 100 + count, 6, $"{count} mệnh đề", point,
            Enumerable.Range(0, count).Select(i => new AttemptOptionSnapshot(Guid.NewGuid(), i + 1, $"ý {i}", truth[i])).ToArray());

    private static AttemptAnswerDto Answer(AttemptQuestionSnapshot q, params bool?[] values) =>
        new(q.Id, [], null, q.Options.Select((o, i) => (o, v: i < values.Length ? values[i] : null)).Where(x => x.v != null)
            .Select(x => new AttemptItemDto(x.o.Id, null, x.v)).ToArray());

    public static void Run()
    {
        // ---- Loại 6, 4 mệnh đề: bảng THPT 2025 (0 / 0,1 / 0,25 / 0,5 / 1)
        var s4 = Statements(4, 1, true, false, true, false);
        var expected = new[] { 0m, 0.1m, 0.25m, 0.5m, 1m };
        for (var right = 0; right <= 4; right++)
        {
            // đúng `right` ý đầu, sai các ý sau
            var values = s4.Options.Select((o, i) => (bool?)(i < right ? o.IsCorrect : !o.IsCorrect)).ToArray();
            var answer = Answer(s4, values);
            Check(AnswerGrading.ScoreFraction(s4, answer, partial: true) == expected[right], $"4 statements, {right} right → {expected[right]}");
            Check(AnswerGrading.ScoreFraction(s4, answer, partial: false) == (right == 4 ? 1m : 0m), $"all-or-nothing, {right} right");
            Check(AnswerGrading.IsCorrect(s4, answer) == (right == 4), "IsCorrect = fully correct");
        }
        // bỏ trống 1 ý (3 ý còn lại đúng) = 3 đúng → 0,5; bỏ trống hết = 0
        Check(AnswerGrading.ScoreFraction(s4, Answer(s4, true, false, true), true) == 0.5m, "blank statement counts as wrong");
        Check(AnswerGrading.ScoreFraction(s4, new AttemptAnswerDto(s4.Id, []), true) == 0m, "empty answer = 0");
        Check(AnswerGrading.ScoreFraction(s4, null, true) == 0m, "no answer = 0");

        // ---- Loại 6, số mệnh đề khác 4: tỉ lệ, làm tròn xuống 2 chữ số
        var s3 = Statements(3, 1, true, true, false);
        Check(AnswerGrading.ScoreFraction(s3, Answer(s3, true, true, true), true) == 0.66m, "3 statements, 2 right → 0.66 (floor)");
        var s5 = Statements(5, 1, true, true, true, true, true);
        Check(AnswerGrading.ScoreFraction(s5, Answer(s5, true, true, true, false, false), true) == 0.6m, "5 statements, 3 right → 0.6");

        // ---- Loại 5 ghép cặp: tỉ lệ cặp đúng
        var mids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var match = new AttemptQuestionSnapshot(Guid.NewGuid(), 300, 5, "Ghép", 2,
            mids.Select((mid, i) => new AttemptOptionSnapshot(Guid.NewGuid(), i + 1, $"L{i}", true, mid, $"R{i}")).ToArray(), MatchOrder: mids);
        var matchAnswer = new AttemptAnswerDto(match.Id, [], null,
            [new(match.Options[0].Id, mids[0]), new(match.Options[1].Id, mids[2]), new(match.Options[2].Id, mids[1])]);
        Check(AnswerGrading.ScoreFraction(match, matchAnswer, true) == 0.33m, "matching 1/3 → 0.33");
        Check(AnswerGrading.ScoreFraction(match, matchAnswer, false) == 0m, "matching all-or-nothing");

        // ---- Loại 3 nhiều đáp án: vẫn đúng/sai cả câu kể cả khi chấm từng phần (QT21-2 a)
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var multi = new AttemptQuestionSnapshot(Guid.NewGuid(), 400, 3, "Nhiều", 1, [new(a, 1, "A", true), new(b, 2, "B", true), new(c, 3, "C", false)]);
        Check(AnswerGrading.ScoreFraction(multi, new AttemptAnswerDto(multi.Id, [a]), true) == 0m, "multiple choice stays all-or-nothing");
        Check(AnswerGrading.ScoreFraction(multi, new AttemptAnswerDto(multi.Id, [a, b, c]), true) == 0m, "select-all gets nothing");
        Check(AnswerGrading.ScoreFraction(multi, new AttemptAnswerDto(multi.Id, [b, a]), true) == 1m, "exact set = 1");

        // ---- Điểm tổng: Point × tỉ lệ, cộng chính xác rồi làm tròn tổng; cách chấm lấy từ snapshot
        var single = new AttemptQuestionSnapshot(Guid.NewGuid(), 500, 2, "Một", 0.25, [new(a, 1, "A", true), new(b, 2, "B", false)]);
        var s4Point2 = s4 with { Point = 2 };
        var draft = new[]
        {
            Answer(s4Point2, true, false, true, true),   // 3 ý đúng → 0,5 × 2 = 1
            new AttemptAnswerDto(single.Id, [a]),         // 0,25
            matchAnswer,                                  // 0,33 × 2 = 0,66
        };
        var questions = new[] { s4Point2, single, match };
        var partialSnap = new AttemptSnapshot(8, 1, 1, "E", "V", questions, null, ScoringPolicies.Partial);
        var score = AttemptScoring.Calculate(partialSnap, draft, 1.9);
        Check(score.RawTotal == 1.91m && score.StoredTotal == 1.91m && score.IsPassed, $"partial total 1.91, got {score.RawTotal}");
        var aonSnap = partialSnap with { ScoringPolicy = ScoringPolicies.AllOrNothing };
        Check(AttemptScoring.Calculate(aonSnap, draft, 1.9).RawTotal == 0.25m, "all-or-nothing total 0.25");
        // Snapshot cũ (v7, JSON không có scoringPolicy) → tất cả-hoặc-không, đọc lại được
        var v7Json = JsonSerializer.Serialize(new AttemptSnapshot(7, 1, 1, "E", "V", questions), Web);
        Check(!v7Json.Contains("scoringPolicy\":\"partial"), "v7 JSON has no partial policy");
        var v7 = JsonSerializer.Deserialize<AttemptSnapshot>(v7Json, Web)!;
        Check(!ScoringPolicies.IsPartial(v7) && AttemptScoring.Calculate(v7, draft, 0).RawTotal == 0.25m, "old snapshot = all-or-nothing");
        var v8 = JsonSerializer.Deserialize<AttemptSnapshot>(JsonSerializer.Serialize(partialSnap, Web), Web)!;
        Check(ScoringPolicies.IsPartial(v8) && AttemptScoring.Calculate(v8, draft, 0).RawTotal == 1.91m, "v8 policy round-trips");
        Check(ScoringPolicies.FromExam(1) == ScoringPolicies.Partial && ScoringPolicies.FromExam(0) == ScoringPolicies.AllOrNothing &&
              ScoringPolicies.IsValidExamValue(1) && !ScoringPolicies.IsValidExamValue(2), "exam policy values");

        // ---- Kết quả từng câu: IsCorrect giữ nghĩa đúng hoàn toàn, ScoreFraction + TimeMs
        var timedDraft = draft.Select((x, i) => x with { TimeMs = (i + 1) * 1000 }).ToArray();
        var outcomes = QuestionOutcomeRules.Evaluate(partialSnap, timedDraft);
        Check(outcomes.Select(x => x.ScoreFraction).SequenceEqual(new[] { 0.5m, 1m, 0.33m }), "outcome fractions");
        Check(outcomes.Select(x => x.IsCorrect).SequenceEqual(new[] { false, true, false }), "outcome IsCorrect = fully correct");
        Check(outcomes.Select(x => x.TimeMs).SequenceEqual(new int?[] { 1000, 2000, 3000 }), "outcome time carried through ValidateDraft");

        // ---- Luyện tập: kiểm tra từng câu hiện đúng một phần; snapshot luyện tập luôn chấm từng phần
        var check = PracticeCheck.Result(s4Point2, draft[0], partial: true);
        Check(!check.IsCorrect && check.ScoreFraction == 0.5m, "practice check partial");

        // ---- Thời gian: âm bị từ chối; vượt thời gian thực bị kẹp; tổng vượt thì co theo tỉ lệ; không gửi thì giữ giá trị cũ
        Check(Throws(() => AttemptSnapshotFactory.ValidateDraft(partialSnap, [new AttemptAnswerDto(single.Id, [a], TimeMs: -1)])), "negative time rejected");
        var validated = AttemptSnapshotFactory.ValidateDraft(partialSnap,
            [new AttemptAnswerDto(single.Id, [a], TimeMs: 90_000), new AttemptAnswerDto(match.Id, [], TimeMs: 30_000)]);
        var clamped = AnswerTiming.Clamp(validated, null, TimeSpan.FromSeconds(60));
        var bySingle = clamped.First(x => x.QuestionId == single.Id).TimeMs; var byMatch = clamped.First(x => x.QuestionId == match.Id).TimeMs;
        Check(bySingle + byMatch <= 60_000 && bySingle > byMatch && clamped.First(x => x.QuestionId == s4Point2.Id).TimeMs == null,
            $"time clamped to elapsed ({bySingle}+{byMatch})");
        var previous = new[] { new AttemptAnswerDto(single.Id, [a], TimeMs: 4_000) };
        var kept = AnswerTiming.Clamp(AttemptSnapshotFactory.ValidateDraft(partialSnap, [new AttemptAnswerDto(single.Id, [a])]), previous, TimeSpan.FromMinutes(5));
        Check(kept.First(x => x.QuestionId == single.Id).TimeMs == 4_000, "missing time keeps previous value");
        var json = JsonSerializer.Serialize(new AttemptAnswerDto(single.Id, [a]), Web);
        Check(!json.Contains("timeMs"), "null TimeMs not serialized");

        Console.WriteLine("PARTIAL_SCORING_THPT_STATEMENTS_MATCHING_SNAPSHOT_V8_OUTCOME_TIMING=PASS (isolated; no SQL/API)");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }
}
