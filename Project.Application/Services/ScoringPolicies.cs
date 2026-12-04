using Project.Domain.ValueObjects;

namespace Project.Application.Services;

/// <summary>
/// T21 (QT21-1, QT21-2): cách chấm của một lượt làm bài, chụp vào snapshot (v8) lúc bắt đầu, không đổi sau đó.
/// - AllOrNothing: mọi loại câu đúng hoặc sai cả câu (hành vi trước T21; snapshot v1–v7 không có trường này).
/// - Partial: câu nhiều mệnh đề (6) và ghép cặp (5) chấm từng phần; loại 1–4 vẫn đúng/sai cả câu.
/// </summary>
public static class ScoringPolicies
{
    public const string AllOrNothing = "allOrNothing";
    public const string Partial = "partial";

    /// <summary>Exams.ScoringPolicy (tinyint): 0 = AllOrNothing, 1 = Partial.</summary>
    public static string FromExam(byte value) => value == 1 ? Partial : AllOrNothing;
    public static bool IsValidExamValue(int value) => value is 0 or 1;

    public static bool IsPartial(AttemptSnapshot snapshot) => snapshot.ScoringPolicy == Partial;

    /// <summary>
    /// Bảng điểm câu đúng/sai 4 ý theo cách chấm kỳ thi tốt nghiệp THPT 2025 (Phần II): đúng 1/2/3/4 ý được
    /// 0,1 / 0,25 / 0,5 / 1 điểm trên câu 1 điểm → tỉ lệ 10% / 25% / 50% / 100%. Đối chiếu văn bản gốc của Bộ trước khi đổi.
    /// </summary>
    public static readonly IReadOnlyList<decimal> ThptFourStatements = [0m, 0.1m, 0.25m, 0.5m, 1m];

    /// <summary>Tỉ lệ k/n làm tròn xuống 2 chữ số (dùng cho ghép cặp và câu nhiều mệnh đề có số ý khác 4).</summary>
    public static decimal Proportion(int correct, int total) =>
        total <= 0 ? 0m : decimal.Floor(correct * 100m / total) / 100m;
}
