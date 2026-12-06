using Project.Api.Services;
using Project.Application.Services;
using Project.Domain.Entities;

/// <summary>
/// T24: hiểu sai theo phương án — gom báo cáo (học viên mắc / có làm câu liên quan / lượt chọn), giữ liên kết khi sửa câu theo
/// nội dung phương án, phương án gắn được, chọn hiểu sai cho thẻ sổ lỗi, sheet Excel. Không SQL/API.
/// </summary>
internal static class MisconceptionSmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("MISCONCEPTION: " + message); }

    public static void Run()
    {
        Guid a = Guid.Parse("00000000-0000-0000-0000-00000000000a"), b = Guid.Parse("00000000-0000-0000-0000-00000000000b"),
            c = Guid.Parse("00000000-0000-0000-0000-00000000000c");
        // Câu 1: phương án 11 (đúng), 12 → M1, 13 → M2. Câu 2 (nhiều đáp án): 21 → M1, 22 → M1, 23 đúng. Câu 3: không liên kết.
        var links = new[]
        {
            new MisconceptionLink(12, 1, 1), new MisconceptionLink(13, 1, 2), new MisconceptionLink(21, 2, 1), new MisconceptionLink(22, 2, 1),
            new MisconceptionLink(12, 1, 99)   // trùng AnswerId → lấy liên kết đầu
        };
        var rows = new[]
        {
            new MisconceptionAnswerRow(a, 1, [12]),          // A mắc M1
            new MisconceptionAnswerRow(a, 2, [21, 22]),      // A mắc M1 (một câu trả lời = 1 lượt dù chọn 2 phương án cùng hiểu sai)
            new MisconceptionAnswerRow(b, 1, [11]),          // B đúng — có làm câu liên quan M1, M2
            new MisconceptionAnswerRow(b, 2, []),            // B bỏ trống — vẫn tính "có làm câu liên quan"
            new MisconceptionAnswerRow(c, 1, [13]),          // C mắc M2
            new MisconceptionAnswerRow(c, 3, [21]),          // Id phương án của câu khác → bỏ qua
        };
        var stats = MisconceptionReport.Build(rows, links);
        Check(stats.Count == 2, $"Two misconceptions hit, got {stats.Count}.");
        var m1 = stats.Single(x => x.MisconceptionId == 1);
        var m2 = stats.Single(x => x.MisconceptionId == 2);
        Check(m1.StudentCount == 1 && m1.ExposedStudents == 3 && m1.Picks == 2 && m1.Rate == 33.3m,
            $"M1: 1 of 3 exposed (A, B, C answered Q1), 2 picks; got {m1.StudentCount}/{m1.ExposedStudents}/{m1.Picks}/{m1.Rate}.");
        Check(m1.Options.Count == 3 && m1.Options.Sum(x => x.Picks) == 3 && m1.QuestionIds.SequenceEqual([1, 2]),
            "M1 options: 12, 21, 22 counted per option; questions 1, 2.");
        Check(m1.Students.Single().UserId == a && m1.Students.Single().Picks == 2, "M1 students: A with 2 picks.");
        Check(m2.StudentCount == 1 && m2.ExposedStudents == 3 && m2.Picks == 1 && m2.Students.Single().UserId == c, "M2: C.");
        Check(stats[0].MisconceptionId == 1, "Ordering: same student count → more picks first.");
        Check(MisconceptionReport.Build([], links).Count == 0 && MisconceptionReport.Build(rows, []).Count == 0, "Empty input → empty.");
        Check(MisconceptionReport.Rate(2, 3) == 66.7m && MisconceptionReport.Rate(1, 0) == 0m, "Rate rounding, zero total.");

        // ---- Phương án gắn được
        Check(MisconceptionReport.IsLinkable(1, false) && MisconceptionReport.IsLinkable(2, false) && MisconceptionReport.IsLinkable(3, false),
            "Wrong options of types 1–3 are linkable.");
        Check(!MisconceptionReport.IsLinkable(2, true) && !MisconceptionReport.IsLinkable(4, false) && !MisconceptionReport.IsLinkable(5, false) &&
              !MisconceptionReport.IsLinkable(6, false), "Correct options and types 4–6 are not.");

        // ---- Giữ liên kết khi sửa câu chưa dùng (đáp án tạo lại)
        var old = new[]
        {
            new MisconceptionCarryOld(" Hai ", false, 7), new MisconceptionCarryOld("Ba", false, 8), new MisconceptionCarryOld("Bốn", false, 9),
            new MisconceptionCarryOld("Hai", false, 10)
        };
        var carried = MisconceptionCarry.Carry(old, [("Hai", false), ("Một", true), ("ba", false), ("Bốn", true), ("Hai ", false), ("Hai", false)], 2);
        Check(carried.SequenceEqual(new int?[] { 7, null, null, null, 10, null }),
            "Same trimmed content keeps link (each old link once, in order); case-sensitive; now-correct option drops link: " +
            string.Join(",", carried.Select(x => x?.ToString() ?? "-")));
        Check(MisconceptionCarry.Carry(old, [("Hai", false)], 4).All(x => x == null), "Type 4 never keeps links.");
        Check(MisconceptionCarry.Carry([], [("Hai", false)], 1).Single() == null, "No old links → nothing kept.");

        // ---- Thẻ sổ lỗi: hiểu sai của phương án sai đã chọn (Id nhỏ nhất có liên kết)
        var of = new Dictionary<int, int> { [12] = 1, [13] = 2 };
        Check(MisconceptionReport.FirstPicked([13, 12], of) == 1 && MisconceptionReport.FirstPicked([11], of) == null &&
              MisconceptionReport.FirstPicked([], of) == null, "FirstPicked.");

        // ---- Kết quả kiểm câu mặc định không có hiểu sai
        var check = new PracticeCheckResult(Guid.NewGuid(), [], false, [], null);
        Check(check.Misconceptions == null, "PracticeCheckResult.Misconceptions defaults to null.");

        Console.WriteLine("MISCONCEPTION_RULES=PASS (isolated; no SQL/API)");
    }
}
