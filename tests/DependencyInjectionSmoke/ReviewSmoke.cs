using Project.Api.Services;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.Entities;

/// <summary>
/// T23: FSRS-6 (đơn vị ngày, giới hạn 180 ngày và ngày thi), đánh giá tự động, sổ lỗi sai (rời sổ), CBM (LAPT, độ chắc chắn
/// trong nháp), phát lại lịch sử trên thẻ. Không SQL/API.
/// Giá trị đối chiếu tính tay từ công thức FSRS-6 công bố (21 tham số mặc định của py-fsrs 6.x); máy không có python
/// nên không chạy py-fsrs trực tiếp.
/// </summary>
internal static class ReviewSmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("REVIEW: " + message); }
    private static bool Near(double a, double b, double eps = 1e-3) => Math.Abs(a - b) < eps;

    public static void Run()
    {
        var t0 = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        var fresh = new FsrsState(null, null, null, 0, 0);

        // ---- Công thức
        Check(Near(Fsrs.InitialStability(FsrsRating.Again), 0.212) && Near(Fsrs.InitialStability(FsrsRating.Good), 2.3065) &&
              Near(Fsrs.InitialStability(FsrsRating.Easy), 8.2956), "S0 = w[G−1].");
        Check(Near(Fsrs.InitialDifficulty(FsrsRating.Again), 6.4133) && Near(Fsrs.InitialDifficulty(FsrsRating.Good), 2.1181, 2e-3),
            $"D0: Again {Fsrs.InitialDifficulty(1)}, Good {Fsrs.InitialDifficulty(3)}.");
        Check(Near(Fsrs.InitialDifficulty(FsrsRating.Easy), 1), "D0 clamped to [1, 10].");
        Check(Near(Fsrs.Retrievability(7.5, 7.5), 0.9, 1e-9) && Near(Fsrs.Retrievability(0, 3), 1, 1e-12), "R(S, S) = 0,9; R(0) = 1.");
        Check(Fsrs.Interval(2.3065) == 2 && Fsrs.Interval(8.2956) == 8 && Fsrs.Interval(0.212) == 1 && Fsrs.Interval(5000) == 180,
            "Interval ≈ S at retention 0,9, clamped to [1, 180].");
        Check(Near(Fsrs.NextDifficulty(5, FsrsRating.Good), 0.001 * (6.4133 - Math.Exp(0.8334 * 3) + 1) + 0.999 * 5, 1e-9),
            "Good keeps D apart from mean reversion toward D0(Easy).");
        Check(Fsrs.NextDifficulty(5, FsrsRating.Again) > 5 && Fsrs.NextDifficulty(5, FsrsRating.Easy) < 5, "Again raises D, Easy lowers D.");

        // ---- Lần ôn đầu
        var good = Fsrs.Review(fresh, FsrsRating.Good, t0);
        Check(good.IntervalDays == 2 && good.DueAtUtc == t0.AddDays(2) && good.State.Reps == 1 && good.State.Lapses == 0, "First Good → 2 days.");
        var again = Fsrs.Review(fresh, FsrsRating.Again, t0);
        Check(again.IntervalDays == 1 && again.State.Lapses == 0, "First Again → 1 day, not a lapse.");
        Check(Fsrs.Review(fresh, FsrsRating.Easy, t0).IntervalDays == 8, "First Easy → 8 days.");

        // ---- Lần ôn thứ hai đúng hạn (2 ngày): nhớ được tăng S, quên giảm S và tính lapse
        var t2 = t0.AddDays(2);
        var r = Fsrs.Retrievability(2, good.State.Stability!.Value);
        var expectedS = 2.3065 * (Math.Exp(1.8722) * (11 - good.State.Difficulty!.Value) * Math.Pow(2.3065, -0.1666) * (Math.Exp(0.796 * (1 - r)) - 1) + 1);
        var second = Fsrs.Review(good.State, FsrsRating.Good, t2);
        Check(Near(second.State.Stability!.Value, expectedS, 1e-9) && second.State.Stability > good.State.Stability && second.IntervalDays > 2,
            $"Recall stability {second.State.Stability} vs {expectedS}.");
        var hard = Fsrs.Review(good.State, FsrsRating.Hard, t2);
        var easy = Fsrs.Review(good.State, FsrsRating.Easy, t2);
        Check(hard.State.Stability < second.State.Stability && easy.State.Stability > second.State.Stability, "Hard < Good < Easy.");
        var lapse = Fsrs.Review(second.State, FsrsRating.Again, t2.AddDays(second.IntervalDays));
        Check(lapse.State.Stability < second.State.Stability && lapse.State.Lapses == 1 && lapse.IntervalDays >= 1, "Again = lapse, S drops.");

        // ---- Ôn lại trong cùng ngày: công thức ngắn hạn, Good không giảm S
        var sameDay = Fsrs.Review(good.State, FsrsRating.Good, t0.AddHours(3));
        Check(sameDay.State.Stability >= good.State.Stability && sameDay.DueAtUtc >= t0.AddHours(3).AddDays(1), "Same-day Good keeps S, due ≥ +1 day.");

        // ---- Giới hạn theo ngày thi
        var capped = Fsrs.Review(fresh, FsrsRating.Easy, t0, examAtUtc: t0.AddDays(5));
        Check(capped.DueAtUtc == t0.AddDays(4) && capped.IntervalDays == 4, "Due capped at exam − 1 day.");
        Check(Fsrs.Review(fresh, FsrsRating.Easy, t0, examAtUtc: t0.AddDays(1.5)).IntervalDays == 8, "Exam < 2 days away → no cap.");
        Check(Fsrs.Review(fresh, FsrsRating.Good, t0, examAtUtc: t0.AddDays(30)).IntervalDays == 2, "Cap does not extend the interval.");
        var big = new FsrsState(400, 3, t0.AddDays(-400), 9, 0);
        Check(Fsrs.Review(big, FsrsRating.Easy, t0).IntervalDays == 180, "Max interval 180 days.");

        // ---- Đánh giá tự động
        Check(ReviewRules.Rating(0, null, false) == FsrsRating.Again && ReviewRules.Rating(0.5m, 3, false) == FsrsRating.Hard &&
              ReviewRules.Rating(1, null, false) == FsrsRating.Good && ReviewRules.Rating(1, null, true) == FsrsRating.Hard &&
              ReviewRules.Rating(1, 1, false) == FsrsRating.Hard && ReviewRules.Rating(1, 3, false) == FsrsRating.Easy &&
              ReviewRules.Rating(1, 3, true) == FsrsRating.Hard && ReviewRules.Rating(1, 2, false) == FsrsRating.Good, "Rating rules.");
        Check(ReviewRules.Median(Enumerable.Range(1, 9)) == null && ReviewRules.Median(Enumerable.Range(1, 10)) == 5.5 &&
              ReviewRules.Median(Enumerable.Range(1, 11)) == 6, "Median needs ≥ 10 samples.");
        Check(ReviewRules.IsSlow(1600, 1000) && !ReviewRules.IsSlow(1500, 1000) && !ReviewRules.IsSlow(9999, null) && !ReviewRules.IsSlow(null, 1000),
            "Slow = > 1,5 × median, only with data.");

        // ---- Sổ lỗi sai
        var nb = ReviewRules.NewNotebook();
        nb = ReviewRules.Apply(nb, 0, 3, "practice", t0);
        Check(nb.InNotebook && nb.WrongCount == 1 && nb.ReasonCode == ReviewRules.ReasonMisconception && nb.LastWrongSourceKind == "practice",
            "Wrong + very sure → notebook with suggested misconception.");
        nb = ReviewRules.Apply(nb, 1, null, "review", t0.AddDays(1));
        nb = ReviewRules.Apply(nb, 1, null, "review", t0.AddDays(1).AddHours(5));
        Check(nb.InNotebook && nb.CorrectStreak == 1, "Two correct on the same day count once.");
        nb = ReviewRules.Apply(nb, 1, null, "review", t0.AddDays(2).AddHours(6));
        Check(!nb.InNotebook && nb.CorrectStreak == 2 && nb.ResolvedAtUtc == t0.AddDays(2).AddHours(6), "Two correct ≥ 1 day apart → resolved.");
        nb = ReviewRules.Apply(nb, 0.5m, null, "exam", t0.AddDays(9));
        Check(nb.InNotebook && nb.CorrectStreak == 0 && nb.WrongCount == 2 && nb.ResolvedAtUtc == null && nb.ReasonCode == ReviewRules.ReasonMisconception,
            "Partial again → back in notebook, reason kept.");
        // Review T23: chuỗi đúng theo ngày lịch giờ VN (22:00 rồi 08:00 hôm sau = 2 ngày), cùng ngày VN chỉ tính 1
        var day = ReviewRules.Apply(ReviewRules.NewNotebook(), 0, null, "practice", t0);
        var evening = new DateTime(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc);   // 22:00 VN
        day = ReviewRules.Apply(day, 1, null, "review", evening);
        Check(ReviewRules.Apply(day, 1, null, "review", evening.AddHours(1.9)).CorrectStreak == 1, "Same VN day (23:54) counts once.");
        Check(ReviewRules.Apply(day, 1, null, "review", evening.AddHours(10)) is { CorrectStreak: 2, InNotebook: false },
            "22:00 then 08:00 next VN day → two days, resolved.");
        // Review T23: kết quả đến muộn (bài thi áp sau lịch kết thúc) — câu sai vẫn vào sổ, đúng muộn không tính
        var late = ReviewRules.Apply(ReviewRules.NewNotebook(), 1, null, "practice", t0.AddDays(2));
        late = ReviewRules.ApplyLate(late, 0, 3, "exam", t0);
        Check(late is { InNotebook: true, WrongCount: 1, CorrectStreak: 0, LastWrongSourceKind: "exam", ReasonCode: ReviewRules.ReasonMisconception }
            && late.LastWrongAtUtc == t0, "Late wrong exam → notebook.");
        var later = ReviewRules.Apply(ReviewRules.NewNotebook(), 0, null, "practice", t0.AddDays(3));
        Check(ReviewRules.ApplyLate(later, 0, null, "exam", t0) is { WrongCount: 2, LastWrongSourceKind: "practice" } x && x.LastWrongAtUtc == t0.AddDays(3),
            "Late wrong keeps newer last-wrong source.");
        Check(ReviewRules.ApplyLate(later, 1, null, "exam", t0) == later, "Late correct ignored.");
        Check(!ReviewRules.Remove(nb, t0).InNotebook && ReviewRules.AddManually(ReviewRules.NewNotebook(), t0) is { InNotebook: true, Origin: "manual" },
            "Remove / add manually.");
        Check(ReviewRules.EndOfTodayUtc(new DateTime(2026, 12, 6, 16, 59, 0, DateTimeKind.Utc)) == new DateTime(2026, 12, 6, 17, 0, 0, DateTimeKind.Utc) &&
              ReviewRules.EndOfTodayUtc(new DateTime(2026, 12, 6, 17, 0, 0, DateTimeKind.Utc)) == new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc),
            "End of today in Vietnam time.");

        // ---- Thẻ (entity): phát lại lịch sử
        var card = new ReviewCard { UserId = Guid.NewGuid(), SourceQuestionId = 7, SubjectId = 1, DueAtUtc = t0, Origin = "wrong" };
        ReviewCardWriter.Review(card, 0, null, null, null, "practice", t0, null, t0);
        Check(card.InNotebook && card.Reps == 1 && card.DueAtUtc == t0.AddDays(1) && card.LastWrongSourceKind == "practice", "Wrong → card in notebook, due +1.");
        ReviewCardWriter.Review(card, 1, null, 90000, 1000, "review", t0.AddDays(1), null, t0);
        Check(card.Reps == 2 && card.CorrectStreak == 1 && card.InNotebook, "Slow correct (Hard) counts toward the streak.");
        ReviewCardWriter.Review(card, 1, null, 900, 1000, "review", t0.AddDays(3), null, t0);
        Check(!card.InNotebook && card.CorrectStreak == 2 && card.DueAtUtc > t0.AddDays(4), "Second correct day → resolved, longer interval.");

        // ---- CBM
        Check(ReviewRules.CbmMark(1, true, 3) == 3 && ReviewRules.CbmMark(0, true, 3) == -6 && ReviewRules.CbmMark(0, true, 2) == -2 &&
              ReviewRules.CbmMark(0, true, 1) == 0 && ReviewRules.CbmMark(0, false, 3) == 0 && ReviewRules.CbmMark(1, true, null) == 1 &&
              ReviewRules.CbmMark(0.5m, true, 2) == 1 && ReviewRules.CbmMark(0.25m, true, 2) == -2, "LAPT marks.");
        Check(PracticeSnapshotFactory.Normalize(3, null, null, null, 5, "end", "mock", 30, cbm: true).Value == null &&
              PracticeSnapshotFactory.Normalize(3, null, null, null, 5, "perQuestion", "practice", null, cbm: true).Value?.Cbm == true,
            "CBM only for practice.");
        Check(PracticeSnapshotFactory.IsCbm("{\"cbm\":true}") && !PracticeSnapshotFactory.IsCbm("{\"cbm\":false}") && !PracticeSnapshotFactory.IsCbm("{}"),
            "CBM flag in criteria.");

        var q1 = Make(1); var q2 = Make(2);
        var snapshot = PracticeSnapshotFactory.Create(1, [q1, q2]);
        var s1 = snapshot.Questions[0]; var s2 = snapshot.Questions[1];
        var right = s1.Options.First(o => o.IsCorrect).Id;
        var draft = new[] { new AttemptAnswerDto(s1.Id, [right], Confidence: 3), new AttemptAnswerDto(s2.Id, [s2.Options.First(o => !o.IsCorrect).Id], Confidence: 2) };
        Check(AttemptSnapshotFactory.ValidateDraft(snapshot, draft).All(x => x.Confidence == null), "Non-CBM drafts drop confidence (exams too).");
        Check(AttemptSnapshotFactory.ValidateDraft(snapshot, draft, keepConfidence: true).Select(x => x.Confidence).SequenceEqual(new int?[] { 3, 2 }),
            "CBM drafts keep confidence.");
        Reject(() => AttemptSnapshotFactory.ValidateDraft(snapshot, [new AttemptAnswerDto(s1.Id, [right], Confidence: 4)], keepConfidence: true), "confidence 4");
        Reject(() => PracticeCheck.Apply(snapshot, [], [], s1.Id, [right], cbm: true), "check without confidence");
        var (checkedDraft, checkedIds) = PracticeCheck.Apply(snapshot, [], [], s1.Id, [right], confidence: 1, cbm: true);
        Check(checkedDraft.Single(x => x.QuestionId == s1.Id).Confidence == 1, "Checked answer stores confidence.");
        var merged = PracticeCheck.Merge(snapshot, checkedDraft, checkedIds, [new AttemptAnswerDto(s1.Id, [right], Confidence: 3)], cbm: true);
        Check(merged.Single(x => x.QuestionId == s1.Id).Confidence == 1, "Locked question keeps its confidence.");
        var outcomes = QuestionOutcomeRules.Evaluate(snapshot, AttemptSnapshotFactory.ValidateDraft(snapshot, draft, keepConfidence: true));
        Check(outcomes.Select(x => x.Confidence).SequenceEqual(new int?[] { 3, 2 }), "Outcomes carry confidence.");
        Console.WriteLine("REVIEW_FSRS6_RATING_NOTEBOOK_CBM_REPLAY=PASS (isolated; no SQL/API)");
    }

    private static Question Make(int id)
    {
        var question = new Question { Id = id, SubjectId = 1, Status = 1, QuestionTypeId = 2, Content = $"Q{id}" };
        for (var i = 0; i < 3; i++)
            question.Answers.Add(new Answer { Id = id * 10 + i, QuestionId = id, Status = 1, Content = $"Option {i}", IsCorrect = i == 0 });
        return question;
    }

    private static void Reject(Action action, string what)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new Exception("REVIEW: accepted " + what);
    }
}
