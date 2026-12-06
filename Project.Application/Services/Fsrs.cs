namespace Project.Application.Services;

/// <summary>Trạng thái FSRS của một thẻ. Stability = null: thẻ mới (chưa ôn lần nào).</summary>
public sealed record FsrsState(double? Stability, double? Difficulty, DateTime? LastReviewAtUtc, int Reps, int Lapses);

/// <summary>Kết quả một lần ôn: trạng thái mới và hạn ôn kế tiếp (UTC).</summary>
public sealed record FsrsResult(FsrsState State, DateTime DueAtUtc, int IntervalDays);

/// <summary>Đánh giá một lần ôn theo FSRS: 1 Again, 2 Hard, 3 Good, 4 Easy.</summary>
public static class FsrsRating
{
    public const int Again = 1, Hard = 2, Good = 3, Easy = 4;
}

/// <summary>
/// To-be T23 (Q23-4 a): bộ lập lịch FSRS-6 tự port, hàm thuần, đơn vị ngày (không learning steps, không fuzz).
/// Công thức và 21 tham số mặc định theo FSRS-6 công bố (open-spaced-repetition, py-fsrs 6.x):
/// R(t,S) = (1 + F·t/S)^(−w20), F = 0,9^(−1/w20) − 1; S0 = w[G−1]; D0 = w4 − e^(w5(G−1)) + 1;
/// D' = w7·D0(Easy) + (1 − w7)·(D + (−w6(G−3))·(10 − D)/9);
/// nhớ được: S' = S·(e^w8·(11 − D)·S^(−w9)·(e^(w10(1−R)) − 1)·(Hard: w15)·(Easy: w16) + 1);
/// quên: S' = min(w11·D^(−w12)·((S+1)^w13 − 1)·e^(w14(1−R)), S / e^(w17·w18));
/// ôn trong cùng ngày (t &lt; 1 ngày): S' = S·e^(w17(G − 3 + w18))·S^(−w19), với G ≥ 3 thì S' ≥ S.
/// Khoảng ôn = round(S/F·(r^(−1/w20) − 1)) với r = mức ghi nhớ mong muốn (0,9 → xấp xỉ S), kẹp [1, MaxIntervalDays].
/// </summary>
public static class Fsrs
{
    public static readonly double[] DefaultParameters =
    [
        0.212, 1.2931, 2.3065, 8.2956, 6.4133, 0.8334, 3.0194, 0.001, 1.8722, 0.1666, 0.796,
        1.4835, 0.0614, 0.2629, 1.6483, 0.6014, 1.8729, 0.5425, 0.0912, 0.0658, 0.1542
    ];

    public const double DesiredRetention = 0.9;
    public const int MaxIntervalDays = 180;
    private const double MinStability = 0.001;

    private static double Decay(double[] w) => -w[20];
    private static double Factor(double[] w) => Math.Pow(0.9, 1 / Decay(w)) - 1;

    /// <summary>Xác suất nhớ sau <paramref name="elapsedDays"/> ngày với độ ổn định S.</summary>
    public static double Retrievability(double elapsedDays, double stability, double[]? parameters = null)
    {
        var w = parameters ?? DefaultParameters;
        return Math.Pow(1 + Factor(w) * Math.Max(0, elapsedDays) / stability, Decay(w));
    }

    /// <summary>Khoảng ôn (ngày) để R rơi xuống mức mong muốn, kẹp [1, max].</summary>
    public static int Interval(double stability, double[]? parameters = null, double retention = DesiredRetention, int maxDays = MaxIntervalDays)
    {
        var w = parameters ?? DefaultParameters;
        var days = stability / Factor(w) * (Math.Pow(retention, 1 / Decay(w)) - 1);
        return (int)Math.Clamp(Math.Round(days, MidpointRounding.AwayFromZero), 1, maxDays);
    }

    public static double InitialStability(int rating, double[]? parameters = null) =>
        Math.Max((parameters ?? DefaultParameters)[rating - 1], MinStability);

    private static double RawInitialDifficulty(int rating, double[] w) => w[4] - Math.Exp(w[5] * (rating - 1)) + 1;
    public static double InitialDifficulty(int rating, double[]? parameters = null) =>
        Math.Clamp(RawInitialDifficulty(rating, parameters ?? DefaultParameters), 1, 10);

    public static double NextDifficulty(double difficulty, int rating, double[]? parameters = null)
    {
        var w = parameters ?? DefaultParameters;
        var delta = -w[6] * (rating - 3);
        var damped = difficulty + delta * (10 - difficulty) / 9;
        return Math.Clamp(w[7] * RawInitialDifficulty(FsrsRating.Easy, w) + (1 - w[7]) * damped, 1, 10);
    }

    public static double RecallStability(double d, double s, double r, int rating, double[]? parameters = null)
    {
        var w = parameters ?? DefaultParameters;
        var hard = rating == FsrsRating.Hard ? w[15] : 1;
        var easy = rating == FsrsRating.Easy ? w[16] : 1;
        return s * (Math.Exp(w[8]) * (11 - d) * Math.Pow(s, -w[9]) * (Math.Exp(w[10] * (1 - r)) - 1) * hard * easy + 1);
    }

    public static double ForgetStability(double d, double s, double r, double[]? parameters = null)
    {
        var w = parameters ?? DefaultParameters;
        var longTerm = w[11] * Math.Pow(d, -w[12]) * (Math.Pow(s + 1, w[13]) - 1) * Math.Exp(w[14] * (1 - r));
        var shortTerm = s / Math.Exp(w[17] * w[18]);
        return Math.Min(longTerm, shortTerm);
    }

    public static double ShortTermStability(double s, int rating, double[]? parameters = null)
    {
        var w = parameters ?? DefaultParameters;
        var next = s * Math.Exp(w[17] * (rating - 3 + w[18])) * Math.Pow(s, -w[19]);
        return rating >= FsrsRating.Good ? Math.Max(next, s) : next;
    }

    /// <summary>
    /// Ghi một lần ôn lúc <paramref name="reviewAtUtc"/>. <paramref name="examAtUtc"/>: giờ bắt đầu lịch thi gần nhất của môn
    /// (Q23-4 a) — hạn ôn ≤ ngày thi − 1 ngày, trừ khi ngày thi còn dưới 2 ngày. Hạn ôn luôn ≥ lúc ôn + 1 ngày.
    /// </summary>
    public static FsrsResult Review(FsrsState state, int rating, DateTime reviewAtUtc, DateTime? examAtUtc = null, double[]? parameters = null)
    {
        if (rating is < FsrsRating.Again or > FsrsRating.Easy) throw new ArgumentOutOfRangeException(nameof(rating));
        var w = parameters ?? DefaultParameters;
        double s, d;
        var lapses = state.Lapses;
        if (state.Stability is not { } oldS || state.Difficulty is not { } oldD || state.LastReviewAtUtc is not { } last)
        {
            s = InitialStability(rating, w);
            d = InitialDifficulty(rating, w);
        }
        else
        {
            var elapsed = Math.Max(0, (reviewAtUtc - last).TotalDays);
            var wholeDays = Math.Floor(elapsed);
            if (wholeDays < 1) s = ShortTermStability(oldS, rating, w);
            else
            {
                var r = Retrievability(wholeDays, oldS, w);
                s = rating == FsrsRating.Again ? ForgetStability(oldD, oldS, r, w) : RecallStability(oldD, oldS, r, rating, w);
            }
            d = NextDifficulty(oldD, rating, w);
            if (rating == FsrsRating.Again) lapses++;
        }
        s = Math.Max(s, MinStability);
        var interval = Interval(s, w);
        var due = reviewAtUtc.AddDays(interval);
        if (examAtUtc is { } exam && exam - reviewAtUtc >= TimeSpan.FromDays(2))
        {
            var cap = exam.AddDays(-1);
            if (due > cap) due = cap;
        }
        if (due < reviewAtUtc.AddDays(1)) due = reviewAtUtc.AddDays(1);
        return new FsrsResult(new FsrsState(s, d, reviewAtUtc, state.Reps + 1, lapses), due,
            (int)Math.Round((due - reviewAtUtc).TotalDays, MidpointRounding.AwayFromZero));
    }
}
