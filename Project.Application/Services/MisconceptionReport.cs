namespace Project.Application.Services;

/// <summary>Một câu trả lời (outcome) dùng để gom hiểu sai: SelectedAnswerIds = Id đáp án GỐC đã chọn.</summary>
public sealed record MisconceptionAnswerRow(Guid UserId, int QuestionId, IReadOnlyList<int> SelectedAnswerIds);

/// <summary>Liên kết phương án sai → hiểu sai (kèm câu chứa phương án).</summary>
public sealed record MisconceptionLink(int AnswerId, int QuestionId, int MisconceptionId);

public sealed record MisconceptionOptionStat(int QuestionId, int AnswerId, int Picks);
public sealed record MisconceptionStudentStat(Guid UserId, int Picks);

/// <summary>
/// Số liệu một hiểu sai. StudentCount = số học viên đã chọn ít nhất một phương án gắn hiểu sai này; ExposedStudents = số học viên
/// có làm (kể cả bỏ trống) ít nhất một câu chứa phương án gắn hiểu sai này; Rate = StudentCount / ExposedStudents (%, 1 chữ số).
/// Picks = số câu trả lời có chọn phương án gắn hiểu sai (một câu trả lời chọn hai phương án cùng hiểu sai tính 1).
/// </summary>
public sealed record MisconceptionStat(int MisconceptionId, int StudentCount, int ExposedStudents, decimal Rate, int Picks,
    IReadOnlyList<MisconceptionOptionStat> Options, IReadOnlyList<MisconceptionStudentStat> Students, IReadOnlyList<int> QuestionIds);

/// <summary>Gợi ý hiểu sai cho học viên (chỉ hiểu sai đang hoạt động).</summary>
public sealed record MisconceptionHint(int Id, string Name, string? Description);

/// <summary>
/// To-be T24: quy tắc "hiểu sai theo phương án" — hàm thuần, không I/O.
/// - Chỉ phương án SAI của câu Đúng/Sai, Một đáp án, Nhiều đáp án (loại 1–3) gắn được, mỗi phương án tối đa một hiểu sai (Q24-2 a).
/// - Báo cáo: gom từ outcome + liên kết hiện tại (Q24-4 a); sắp theo số học viên mắc, số lượt chọn, rồi Id.
/// - Giữ liên kết khi sửa câu: xem <see cref="Project.Domain.Entities.MisconceptionCarry"/>.
/// </summary>
public static class MisconceptionReport
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;

    public static bool IsLinkableType(int questionTypeId) =>
        Project.Domain.Entities.MisconceptionCarry.IsLinkableType(questionTypeId);

    public static bool IsLinkable(int questionTypeId, bool isCorrect) => IsLinkableType(questionTypeId) && !isCorrect;

    public static IReadOnlyList<MisconceptionStat> Build(IEnumerable<MisconceptionAnswerRow> rows, IEnumerable<MisconceptionLink> links)
    {
        var linkList = links.GroupBy(x => x.AnswerId).Select(g => g.First()).ToList();
        var byAnswer = linkList.ToDictionary(x => x.AnswerId);
        var misconceptionsOfQuestion = linkList.GroupBy(x => x.QuestionId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.MisconceptionId).Distinct().ToList());
        var exposed = new Dictionary<int, HashSet<Guid>>();
        var students = new Dictionary<int, Dictionary<Guid, int>>();
        var options = new Dictionary<(int M, int Q, int A), int>();
        var picks = new Dictionary<int, int>();

        foreach (var row in rows)
        {
            if (!misconceptionsOfQuestion.TryGetValue(row.QuestionId, out var related)) continue;
            foreach (var m in related)
            {
                if (!exposed.TryGetValue(m, out var set)) exposed[m] = set = [];
                set.Add(row.UserId);
            }
            var hit = new HashSet<int>();
            foreach (var answerId in row.SelectedAnswerIds.Distinct())
            {
                // Liên kết phải thuộc đúng câu của câu trả lời (phòng Id lạ)
                if (!byAnswer.TryGetValue(answerId, out var link) || link.QuestionId != row.QuestionId) continue;
                var key = (link.MisconceptionId, link.QuestionId, link.AnswerId);
                options[key] = options.GetValueOrDefault(key) + 1;
                hit.Add(link.MisconceptionId);
            }
            foreach (var m in hit)
            {
                picks[m] = picks.GetValueOrDefault(m) + 1;
                if (!students.TryGetValue(m, out var perUser)) students[m] = perUser = [];
                perUser[row.UserId] = perUser.GetValueOrDefault(row.UserId) + 1;
            }
        }

        return students.Select(kv =>
            {
                var m = kv.Key;
                var exposedCount = exposed.TryGetValue(m, out var e) ? e.Count : kv.Value.Count;
                var optionStats = options.Where(x => x.Key.M == m)
                    .Select(x => new MisconceptionOptionStat(x.Key.Q, x.Key.A, x.Value))
                    .OrderByDescending(x => x.Picks).ThenBy(x => x.QuestionId).ThenBy(x => x.AnswerId).ToList();
                return new MisconceptionStat(m, kv.Value.Count, exposedCount, Rate(kv.Value.Count, exposedCount), picks[m],
                    optionStats,
                    kv.Value.Select(x => new MisconceptionStudentStat(x.Key, x.Value)).OrderByDescending(x => x.Picks).ThenBy(x => x.UserId).ToList(),
                    optionStats.Select(x => x.QuestionId).Distinct().ToList());
            })
            .OrderByDescending(x => x.StudentCount).ThenByDescending(x => x.Picks).ThenBy(x => x.MisconceptionId).ToList();
    }

    public static decimal Rate(int count, int total) =>
        total <= 0 ? 0m : decimal.Round(100m * count / total, 1, MidpointRounding.AwayFromZero);


    /// <summary>Hiểu sai của phương án sai được chọn đầu tiên (theo thứ tự Id gốc) có liên kết — dùng cho thẻ sổ lỗi.</summary>
    public static int? FirstPicked(IEnumerable<int> selectedSourceAnswerIds, IReadOnlyDictionary<int, int> misconceptionOfAnswer) =>
        selectedSourceAnswerIds.Distinct().OrderBy(x => x)
            .Select(x => misconceptionOfAnswer.TryGetValue(x, out var m) ? (int?)m : null).FirstOrDefault(x => x != null);
}
