namespace Project.Application.Services;

/// <summary>
/// To-be T22 (Q22-3): ngưỡng phân tích chất lượng câu hỏi, cấu hình ở appsettings <c>ItemAnalysis:*</c>.
/// Cờ độ khó cần ≥ MinAnswers lượt; cờ độ phân biệt / đáp án nghi sai / phương án không hiệu quả cần ≥ MinDiscrimination lượt.
/// Tỉ lệ là số 0–1.
/// </summary>
public sealed record ItemAnalysisOptions(int MinAnswers = 10, int MinDiscrimination = 30, decimal TooHardBelow = 0.2m,
    decimal TooEasyAbove = 0.9m, decimal WeakDiscriminationBelow = 0.2m, decimal IneffectiveDistractorBelow = 0.05m,
    int CacheSeconds = 300)
{
    public ItemAnalysisOptions Validate()
    {
        if (MinAnswers is < 1 or > 100000) throw new InvalidOperationException("ItemAnalysis:MinAnswers must be 1..100000.");
        if (MinDiscrimination < 4 || MinDiscrimination > 100000) throw new InvalidOperationException("ItemAnalysis:MinDiscrimination must be 4..100000.");
        if (!(TooHardBelow > 0 && TooHardBelow < TooEasyAbove && TooEasyAbove < 1))
            throw new InvalidOperationException("ItemAnalysis thresholds must satisfy 0 < TooHardBelow < TooEasyAbove < 1.");
        if (WeakDiscriminationBelow is <= 0 or >= 1) throw new InvalidOperationException("ItemAnalysis:WeakDiscriminationBelow must be in (0, 1).");
        if (IneffectiveDistractorBelow is <= 0 or >= 1) throw new InvalidOperationException("ItemAnalysis:IneffectiveDistractorBelow must be in (0, 1).");
        if (CacheSeconds is < 0 or > 86400) throw new InvalidOperationException("ItemAnalysis:CacheSeconds must be 0..86400.");
        return this;
    }
}

/// <summary>Kết quả một câu trong một lượt (AttemptId = lượt thi). Fraction = tỉ lệ điểm 0–1 (T21).</summary>
public sealed record ItemResponse(Guid AttemptId, int QuestionId, decimal Fraction, IReadOnlyList<int> SelectedAnswerIds, string? AnswerText = null);

/// <summary>Phương án của câu theo snapshot lúc thi (gộp mọi đề chứa câu). IsCorrect chỉ dùng nội bộ.</summary>
public sealed record ItemOption(int QuestionId, int AnswerId, bool IsCorrect);

/// <summary>Một phương án SAI: tỉ lệ chọn (%) chung, ở nhóm trên và nhóm dưới (27%).</summary>
public sealed record ItemDistractorStat(int AnswerId, int Count, decimal Rate, decimal? UpperRate, decimal? LowerRate, bool Ineffective);

/// <summary>Câu điền ngắn: câu trả lời sai (đã chuẩn hóa) phổ biến.</summary>
public sealed record ItemWrongText(string Text, int Count, decimal Rate);

/// <summary>
/// Số liệu một câu. P = độ khó (trung bình tỉ lệ điểm, 0–1) và khoảng Wilson 95% (PLow–PHigh). Discrimination = point-biserial
/// hiệu chỉnh (câu so với điểm phần còn lại của lượt). IndexD = trung bình nhóm trên − nhóm dưới. KeyUpperRate/KeyLowerRate (%):
/// điểm trung bình của câu ở hai nhóm. Không chứa đáp án đúng.
/// </summary>
public sealed record ItemStat(int QuestionId, int Answers, decimal P, decimal PLow, decimal PHigh, decimal? Discrimination, decimal? IndexD,
    decimal? KeyUpperRate, decimal? KeyLowerRate, int GroupSize, IReadOnlyList<ItemDistractorStat> Distractors,
    IReadOnlyList<ItemWrongText> WrongTexts, IReadOnlyList<string> Flags, bool LowData);

/// <summary>
/// To-be T22 (Q22-2/3, ý tưởng 11): phân tích chất lượng câu hỏi theo lý thuyết trắc nghiệm cổ điển. Hàm thuần, không I/O.
/// - Điểm phần còn lại của lượt = trung bình tỉ lệ điểm các câu KHÁC trong cùng lượt (chuẩn hóa nên gộp được nhiều đề có độ dài khác nhau).
/// - Nhóm trên / dưới: 27% lượt (làm tròn, tối thiểu 1) có điểm phần còn lại cao nhất / thấp nhất; hòa theo AttemptId.
/// - Cờ: tooHard, tooEasy, weakDiscrimination, suspectKey (r &lt; 0, hoặc nhóm trên chọn một phương án sai nhiều hơn chọn đáp án đúng
///   của nhóm trên), ineffectiveDistractor (phương án sai &lt; ngưỡng), lowData (&lt; MinDiscrimination lượt).
/// </summary>
public static class ItemAnalysis
{
    public const string TooHard = "tooHard";
    public const string TooEasy = "tooEasy";
    public const string WeakDiscrimination = "weakDiscrimination";
    public const string SuspectKey = "suspectKey";
    public const string IneffectiveDistractor = "ineffectiveDistractor";
    public const string LowData = "lowData";
    /// <summary>To-be T29 (Q29-11 a): câu AI (đã duyệt) đủ dữ liệu mà phân biệt yếu / đáp án nghi sai / quá dễ → cần xem lại.</summary>
    public const string AiReview = "aiReview";
    public static readonly string[] AiReviewFlags = [WeakDiscrimination, SuspectKey, TooEasy];
    public static bool NeedsAiReview(IReadOnlyCollection<string> flags, bool lowData) => !lowData && flags.Any(AiReviewFlags.Contains);
    public const double Z95 = 1.959963984540054;
    public const int MaxWrongTexts = 3;

    public static IReadOnlyList<ItemStat> Build(IReadOnlyList<ItemResponse> responses, IReadOnlyList<ItemOption> options, ItemAnalysisOptions o)
    {
        // Mỗi lượt chỉ tính một lần mỗi câu (phòng dữ liệu trùng): giữ dòng đầu tiên
        var rows = responses.GroupBy(r => (r.AttemptId, r.QuestionId)).Select(g => g.First()).ToList();
        var attemptTotals = rows.GroupBy(r => r.AttemptId)
            .ToDictionary(g => g.Key, g => (Sum: g.Sum(x => Clamp(x.Fraction)), Count: g.Count()));
        var optionsByQuestion = options.GroupBy(x => x.QuestionId).ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<ItemStat>();
        foreach (var item in rows.GroupBy(r => r.QuestionId))
        {
            var list = item.ToList();
            var n = list.Count;
            var p = list.Average(x => Clamp(x.Fraction));
            var (low, high) = Wilson((double)p, n);

            // Điểm phần còn lại: bỏ lượt chỉ có một câu (không có phần còn lại)
            var paired = list.Where(x => attemptTotals[x.AttemptId].Count > 1)
                .Select(x =>
                {
                    var total = attemptTotals[x.AttemptId];
                    return (Row: x, Item: (double)Clamp(x.Fraction), RestScore: (double)((total.Sum - Clamp(x.Fraction)) / (total.Count - 1)));
                }).ToList();
            var r = Pearson(paired.Select(x => x.Item).ToList(), paired.Select(x => x.RestScore).ToList());

            int group = 0;
            decimal? d = null, keyUpper = null, keyLower = null;
            List<ItemResponse> upper = [], lower = [];
            if (paired.Count >= 4)
            {
                group = Math.Max(1, (int)Math.Round(paired.Count * 0.27, MidpointRounding.AwayFromZero));
                var ordered = paired.OrderByDescending(x => x.RestScore).ThenBy(x => x.Row.AttemptId).ToList();
                upper = ordered.Take(group).Select(x => x.Row).ToList();
                lower = ordered.Skip(ordered.Count - group).Select(x => x.Row).ToList();
                var upperMean = upper.Average(x => Clamp(x.Fraction));
                var lowerMean = lower.Average(x => Clamp(x.Fraction));
                d = decimal.Round(upperMean - lowerMean, 3, MidpointRounding.ToEven);
                keyUpper = Percent(upperMean);
                keyLower = Percent(lowerMean);
            }

            // Review T22 (10): cờ về độ phân biệt cần đủ số CẶP có điểm phần còn lại (không tính lượt chỉ có một câu)
            var enough = paired.Count >= o.MinDiscrimination;
            var distractors = new List<ItemDistractorStat>();
            var wrong = optionsByQuestion.GetValueOrDefault(item.Key) ?? [];
            var keyIds = wrong.Where(x => x.IsCorrect).Select(x => x.AnswerId).ToHashSet();
            foreach (var answerId in wrong.Where(x => !keyIds.Contains(x.AnswerId)).Select(x => x.AnswerId).Distinct().OrderBy(x => x))
            {
                var count = list.Count(x => x.SelectedAnswerIds.Contains(answerId));
                var rate = Percent((decimal)count / n);
                decimal? upRate = upper.Count == 0 ? null : Percent((decimal)upper.Count(x => x.SelectedAnswerIds.Contains(answerId)) / upper.Count);
                decimal? lowRate = lower.Count == 0 ? null : Percent((decimal)lower.Count(x => x.SelectedAnswerIds.Contains(answerId)) / lower.Count);
                distractors.Add(new ItemDistractorStat(answerId, count, rate, upRate, lowRate,
                    enough && (decimal)count / n < o.IneffectiveDistractorBelow));
            }
            // Review T22 (2): so phương án sai với tỉ lệ nhóm trên CHỌN đáp án đúng (ít được chọn nhất) — đúng cả câu nhiều đáp án
            // (điểm trung bình của câu loại 3 chấm cả-hoặc-không thấp hơn nhiều so với tỉ lệ chọn từng đáp án). Chỉ dùng nội bộ.
            decimal? keyChoiceUpper = upper.Count == 0 ? null : keyIds.Count == 0 ? keyUpper
                : keyIds.Min(id => Percent((decimal)upper.Count(x => x.SelectedAnswerIds.Contains(id)) / upper.Count));
            var wrongTexts = list.Where(x => x.AnswerText != null && Clamp(x.Fraction) < 1m).GroupBy(x => x.AnswerText!)
                .Select(g => new ItemWrongText(g.Key, g.Count(), Percent((decimal)g.Count() / n)))
                .OrderByDescending(x => x.Count).ThenBy(x => x.Text, StringComparer.Ordinal).Take(MaxWrongTexts).ToList();

            var flags = new List<string>();
            if (n >= o.MinAnswers && p < o.TooHardBelow) flags.Add(TooHard);
            if (n >= o.MinAnswers && p > o.TooEasyAbove) flags.Add(TooEasy);
            if (enough && r != null && r.Value < o.WeakDiscriminationBelow) flags.Add(WeakDiscrimination);
            if (enough && (r is < 0m || keyChoiceUpper != null && distractors.Any(x => x.UpperRate > keyChoiceUpper))) flags.Add(SuspectKey);
            if (distractors.Any(x => x.Ineffective)) flags.Add(IneffectiveDistractor);
            if (!enough) flags.Add(LowData);

            result.Add(new ItemStat(item.Key, n, decimal.Round(p, 3, MidpointRounding.ToEven), low, high, r, d, keyUpper, keyLower, group,
                distractors, wrongTexts, flags, !enough));
        }
        return result
            .OrderByDescending(x => x.Flags.Contains(SuspectKey))
            .ThenByDescending(x => x.Flags.Count(f => f != LowData))
            .ThenBy(x => x.P).ThenBy(x => x.QuestionId).ToList();
    }

    private static decimal Clamp(decimal value) => value < 0 ? 0 : value > 1 ? 1 : value;

    private static decimal Percent(decimal fraction) => decimal.Round(100m * fraction, 1, MidpointRounding.ToEven);

    /// <summary>Khoảng Wilson 95% cho tỉ lệ (cho phép tỉ lệ lẻ — đúng một phần); làm tròn 3 chữ số.</summary>
    public static (decimal Low, decimal High) Wilson(double p, int n)
    {
        if (n <= 0) return (0m, 1m);
        var z2 = Z95 * Z95;
        var denominator = 1 + z2 / n;
        var center = (p + z2 / (2 * n)) / denominator;
        var half = Z95 * Math.Sqrt(Math.Max(0, p * (1 - p) / n + z2 / (4.0 * n * n))) / denominator;
        return (decimal.Round((decimal)Math.Max(0, center - half), 3, MidpointRounding.ToEven),
            decimal.Round((decimal)Math.Min(1, center + half), 3, MidpointRounding.ToEven));
    }

    /// <summary>Hệ số tương quan Pearson; null khi &lt; 3 cặp hoặc một biến không đổi. Làm tròn 3 chữ số.</summary>
    public static decimal? Pearson(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        var n = x.Count;
        if (n < 3 || y.Count != n) return null;
        double mx = x.Average(), my = y.Average(), sxy = 0, sxx = 0, syy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = x[i] - mx; var dy = y[i] - my;
            sxy += dx * dy; sxx += dx * dx; syy += dy * dy;
        }
        if (sxx < 1e-12 || syy < 1e-12) return null;
        var r = Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1);
        return decimal.Round((decimal)r, 3, MidpointRounding.ToEven);
    }
}
