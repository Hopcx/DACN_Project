using Project.Application.DTOs.AttemptDTO;

namespace Project.Application.Services;

/// <summary>
/// T21 (QT21-5): thời gian làm từng câu do client báo — chỉ để phân tích, không ảnh hưởng điểm, nên không tin tuyệt đối:
/// - câu không gửi TimeMs → giữ giá trị đã lưu ở lần trước (client cũ, hoặc request không đo thời gian);
/// - mỗi câu không vượt thời gian thực đã trôi kể từ lúc bắt đầu (cộng ân hạn);
/// - tổng các câu không vượt thời gian đó (nếu vượt, co tất cả theo cùng tỉ lệ).
/// </summary>
public static class AnswerTiming
{
    public static IReadOnlyList<AttemptAnswerDto> Clamp(IReadOnlyList<AttemptAnswerDto> answers,
        IReadOnlyList<AttemptAnswerDto>? previous, TimeSpan elapsed)
    {
        var limit = (long)Math.Clamp(elapsed.TotalMilliseconds, 0, int.MaxValue);
        var before = (previous ?? []).GroupBy(x => x.QuestionId).ToDictionary(g => g.Key, g => g.First().TimeMs);
        var times = answers.Select(x =>
        {
            var value = x.TimeMs ?? (before.TryGetValue(x.QuestionId, out var kept) ? kept : null);
            return value.HasValue ? Math.Min(Math.Max(value.Value, 0L), limit) : (long?)null;
        }).ToArray();
        var total = times.Sum(x => x ?? 0);
        if (total > limit && total > 0)
            for (var i = 0; i < times.Length; i++)
                if (times[i].HasValue) times[i] = times[i]!.Value * limit / total;
        return Array.AsReadOnly(answers.Select((x, i) => x with { TimeMs = times[i].HasValue ? (int)times[i]!.Value : null }).ToArray());
    }
}
