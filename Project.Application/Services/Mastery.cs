namespace Project.Application.Services;

/// <summary>To-be T22 (Q22-5): cấu hình <c>Mastery:*</c> — half-life (ngày) giảm trọng số dữ liệu cũ, độ rộng khoảng để gắn "chưa chắc chắn".</summary>
public sealed record MasteryOptions(double HalfLifeDays = 30, decimal UncertainWidth = 35)
{
    public MasteryOptions Validate()
    {
        if (!(HalfLifeDays >= 1 && HalfLifeDays <= 3650)) throw new InvalidOperationException("Mastery:HalfLifeDays must be 1..3650.");
        if (UncertainWidth is <= 0 or > 100) throw new InvalidOperationException("Mastery:UncertainWidth must be in (0, 100].");
        return this;
    }
}

/// <summary>Một câu đã làm: tỉ lệ điểm 0–1 (T21) và thời điểm chốt.</summary>
public sealed record MasteryEvidence(decimal Fraction, DateTime FinishedAtUtc);

/// <summary>
/// Ước lượng thành thạo (%, 1 chữ số): Mean = trung bình hậu nghiệm, Low–High = khoảng tin cậy 95% (equal-tailed),
/// EffectiveN = tổng trọng số (số câu "hiệu dụng" sau giảm trọng số). Level theo ngưỡng T11 trên Mean; Insufficient khi
/// SỐ CÂU THẬT &lt; MinQuestions (như T11 — review T22: dữ liệu cũ không làm mất mức). Uncertain khi độ rộng khoảng
/// &gt; UncertainWidth, EffectiveN &lt; MinQuestions hoặc chưa đủ dữ liệu.
/// </summary>
public sealed record MasteryEstimate(decimal Mean, decimal Low, decimal High, decimal EffectiveN, string Level, bool Uncertain);

/// <summary>
/// To-be T22 (Q22-5, ý tưởng 4): mức thành thạo Beta–Binomial. Prior Beta(1,1); mỗi câu đóng góp trọng số
/// w = 0,5^(tuổi/half-life) vào α (w·tỉ lệ điểm) và β (w·(1 − tỉ lệ điểm)) — đúng một phần tính một phần. Hàm thuần.
/// </summary>
public static class Mastery
{
    public static MasteryEstimate Estimate(IEnumerable<MasteryEvidence> evidence, DateTime nowUtc, MasteryOptions o, AnalysisThresholds t)
    {
        var (a, b, n, count) = Accumulate(evidence, nowUtc, o);
        var meanPct = Round(100 * a / (a + b));
        var lowPct = Round(100 * BetaQuantile(0.025, a, b));
        var highPct = Round(100 * BetaQuantile(0.975, a, b));
        var level = LevelOf(meanPct, count, t);
        var uncertain = level == AnalysisRules.Insufficient || n < t.MinQuestions || highPct - lowPct > o.UncertainWidth;
        return new MasteryEstimate(meanPct, lowPct, highPct, decimal.Round((decimal)n, 1, MidpointRounding.ToEven), level, uncertain);
    }

    /// <summary>Review T22 (4): chỉ mức (không tìm phân vị) — dùng khi xếp loại nhiều học viên.</summary>
    public static string Level(IEnumerable<MasteryEvidence> evidence, DateTime nowUtc, MasteryOptions o, AnalysisThresholds t)
    {
        var (a, b, _, count) = Accumulate(evidence, nowUtc, o);
        return LevelOf(Round(100 * a / (a + b)), count, t);
    }

    private static (double A, double B, double N, int Count) Accumulate(IEnumerable<MasteryEvidence> evidence, DateTime nowUtc, MasteryOptions o)
    {
        double a = 1, b = 1, n = 0;
        var count = 0;
        foreach (var e in evidence)
        {
            var age = Math.Max(0, (nowUtc - e.FinishedAtUtc).TotalDays);
            var w = Math.Pow(0.5, age / o.HalfLifeDays);
            var f = (double)(e.Fraction < 0 ? 0 : e.Fraction > 1 ? 1 : e.Fraction);
            a += w * f; b += w * (1 - f); n += w; count++;
        }
        return (a, b, n, count);
    }

    private static string LevelOf(decimal meanPct, int count, AnalysisThresholds t) =>
        count < t.MinQuestions ? AnalysisRules.Insufficient
        : meanPct < t.WeakBelow ? AnalysisRules.Weak
        : meanPct < t.ImproveBelow ? AnalysisRules.NeedsImprovement
        : meanPct < t.GoodFrom ? AnalysisRules.Fair : AnalysisRules.Good;

    private static decimal Round(double value) => decimal.Round((decimal)value, 1, MidpointRounding.ToEven);

    /// <summary>Phân vị của Beta(a, b) bằng chia đôi trên hàm beta không đầy đủ chuẩn hóa (sai số &lt; 1e-9).</summary>
    public static double BetaQuantile(double p, double a, double b)
    {
        double lo = 0, hi = 1;
        for (var i = 0; i < 60; i++)
        {
            var mid = (lo + hi) / 2;
            if (RegularizedBeta(mid, a, b) < p) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }

    /// <summary>I_x(a, b) — Numerical Recipes (betacf, Lentz).</summary>
    public static double RegularizedBeta(double x, double a, double b)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        var front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
        return x < (a + 1) / (a + b + 2) ? front * ContinuedFraction(x, a, b) / a : 1 - front * ContinuedFraction(1 - x, b, a) / b;
    }

    private static double ContinuedFraction(double x, double a, double b)
    {
        const double tiny = 1e-300, eps = 1e-14;
        double qab = a + b, qap = a + 1, qam = a - 1, c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < tiny) d = tiny;
        d = 1 / d;
        var h = d;
        for (var m = 1; m <= 300; m++)
        {
            var m2 = 2 * m;
            var aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d; h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d;
            var del = d * c;
            h *= del;
            if (Math.Abs(del - 1) < eps) break;
        }
        return h;
    }

    private static readonly double[] Lanczos =
    [
        0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059,
        12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7
    ];

    /// <summary>ln Γ(x), x &gt; 0 (Lanczos g = 7).</summary>
    public static double LogGamma(double x)
    {
        if (x < 0.5) return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * x))) - LogGamma(1 - x);
        x -= 1;
        var sum = Lanczos[0];
        for (var i = 1; i < 9; i++) sum += Lanczos[i] / (x + i);
        var t = x + 7.5;
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(sum);
    }
}
