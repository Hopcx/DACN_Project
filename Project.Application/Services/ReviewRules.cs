namespace Project.Application.Services;

/// <summary>Phần "sổ lỗi sai" của thẻ ôn (To-be T23, Q23-7).</summary>
public sealed record NotebookState(bool InNotebook, string Origin, string? ReasonCode, int CorrectStreak, DateTime? LastCorrectAtUtc,
    int WrongCount, DateTime? LastWrongAtUtc, string? LastWrongSourceKind, DateTime? ResolvedAtUtc);

/// <summary>
/// To-be T23: quy tắc thuần của vòng ôn tập.
/// - Đánh giá tự động (Q23-5 a): sai → Again; đúng một phần → Hard; đúng hoàn toàn → Good, trừ khi chậm (Hard),
///   CBM "không chắc" (Hard) hoặc CBM "rất chắc" và không chậm (Easy).
/// - "Chậm": thời gian &gt; 1,5 × trung vị của câu, chỉ khi có ≥ <see cref="MinTimedSamples"/> lượt có thời gian.
/// - Sổ lỗi (Q23-7 a): sai/đúng một phần → vào sổ; rời sổ khi đúng hoàn toàn 2 lần liên tiếp ở hai ngày lịch khác nhau (giờ VN).
/// - CBM (Q23-8 a): LAPT — đúng 1/2/3, sai 0/−2/−6; đúng một phần ≥ 0,5 tính như đúng (nhân tỉ lệ), &lt; 0,5 như sai.
/// </summary>
public static class ReviewRules
{
    public const string OriginWrong = "wrong";
    public const string OriginManual = "manual";
    public const int MinTimedSamples = 10;
    public const double SlowFactor = 1.5;
    public const int StreakToResolve = 2;
    public const int MaxNoteLength = 200;
    public const string ReasonMisconception = "misconception";

    /// <summary>Mã lý do sai: chưa học, hiểu sai khái niệm, đọc sai đề, tính nhầm, hết giờ/đoán.</summary>
    public static readonly IReadOnlyList<string> Reasons = ["notLearned", ReasonMisconception, "misread", "calculation", "guess"];

    public static bool IsReason(string? code) => code != null && Reasons.Contains(code);

    /// <summary>Mốc "hết hôm nay" (UTC) theo giờ Việt Nam (UTC+7): thẻ có hạn ≤ mốc này là đến hạn hôm nay.</summary>
    public static DateTime EndOfTodayUtc(DateTime nowUtc, int offsetHours = 7) =>
        nowUtc.AddHours(offsetHours).Date.AddDays(1).AddHours(-offsetHours);

    /// <summary>Độ chắc chắn hợp lệ: 1 (không chắc), 2 (khá chắc), 3 (rất chắc).</summary>
    public static bool IsConfidence(int? value) => value is null or (>= 1 and <= 3);

    public static bool IsSlow(int? timeMs, double? medianMs) =>
        timeMs is { } t && medianMs is { } m && m > 0 && t > SlowFactor * m;

    public static int Rating(decimal fraction, int? confidence, bool slow)
    {
        if (fraction <= 0) return FsrsRating.Again;
        if (fraction < 1) return FsrsRating.Hard;
        if (confidence == 1 || slow) return FsrsRating.Hard;
        return confidence == 3 ? FsrsRating.Easy : FsrsRating.Good;
    }

    /// <summary>Trung vị (ms) nếu đủ mẫu, ngược lại null.</summary>
    public static double? Median(IEnumerable<int> times)
    {
        var sorted = times.Where(x => x > 0).OrderBy(x => x).ToArray();
        if (sorted.Length < MinTimedSamples) return null;
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + (double)sorted[mid]) / 2;
    }

    public static NotebookState NewNotebook() => new(false, OriginWrong, null, 0, null, 0, null, null, null);

    /// <summary>Cập nhật phần sổ lỗi sau một lần làm câu (đã chốt) lúc <paramref name="atUtc"/>.</summary>
    public static NotebookState Apply(NotebookState s, decimal fraction, int? confidence, string sourceKind, DateTime atUtc)
    {
        if (fraction < 1)
        {
            var reason = s.ReasonCode ?? (confidence == 3 ? ReasonMisconception : null);
            return s with
            {
                InNotebook = true, Origin = s.InNotebook ? s.Origin : OriginWrong, ReasonCode = reason,
                CorrectStreak = 0, LastCorrectAtUtc = null, WrongCount = s.WrongCount + 1,
                LastWrongAtUtc = atUtc, LastWrongSourceKind = sourceKind, ResolvedAtUtc = null
            };
        }
        // Đúng hoàn toàn: chỉ tính vào chuỗi khi khác ngày lịch (giờ VN) với lần đúng trước (review T23)
        var counts = s.LastCorrectAtUtc is not { } last || atUtc >= EndOfTodayUtc(last);
        var next = counts ? s with { CorrectStreak = s.CorrectStreak + 1, LastCorrectAtUtc = atUtc } : s;
        return next.InNotebook && next.CorrectStreak >= StreakToResolve ? next with { InNotebook = false, ResolvedAtUtc = atUtc } : next;
    }

    /// <summary>
    /// Review T23: kết quả đến muộn (cũ hơn lần ôn cuối của thẻ — vd. bài thi chỉ được áp sau khi lịch kết thúc).
    /// Không đổi FSRS; câu sai/đúng một phần vẫn vào sổ (Q23-2), tăng số lần sai, reset chuỗi đúng.
    /// Câu đúng đến muộn không tính vào chuỗi.
    /// </summary>
    public static NotebookState ApplyLate(NotebookState s, decimal fraction, int? confidence, string sourceKind, DateTime atUtc)
    {
        if (fraction >= 1) return s;
        var newer = s.LastWrongAtUtc is not { } lastWrong || atUtc >= lastWrong;
        return s with
        {
            InNotebook = true, Origin = s.InNotebook ? s.Origin : OriginWrong,
            ReasonCode = s.ReasonCode ?? (confidence == 3 ? ReasonMisconception : null),
            CorrectStreak = 0, LastCorrectAtUtc = null, WrongCount = s.WrongCount + 1,
            LastWrongAtUtc = newer ? atUtc : s.LastWrongAtUtc, LastWrongSourceKind = newer ? sourceKind : s.LastWrongSourceKind,
            ResolvedAtUtc = null
        };
    }

    /// <summary>Học viên tự thêm câu vào sổ.</summary>
    public static NotebookState AddManually(NotebookState s, DateTime atUtc) => s.InNotebook ? s
        : s with { InNotebook = true, Origin = OriginManual, CorrectStreak = 0, LastCorrectAtUtc = null, ResolvedAtUtc = null };

    /// <summary>Học viên tự bỏ câu khỏi sổ (thẻ vẫn còn để ôn).</summary>
    public static NotebookState Remove(NotebookState s, DateTime atUtc) => !s.InNotebook ? s
        : s with { InNotebook = false, ResolvedAtUtc = atUtc };

    /// <summary>Điểm CBM của một câu. Không trả lời → 0; trả lời mà thiếu độ chắc chắn → tính là 1.</summary>
    public static decimal CbmMark(decimal fraction, bool answered, int? confidence)
    {
        if (!answered) return 0m;
        var c = confidence is >= 1 and <= 3 ? confidence.Value : 1;
        if (fraction >= 0.5m) return c * fraction;
        return c switch { 1 => 0m, 2 => -2m, _ => -6m };
    }
}
