using Project.Application.DTOs.AttemptDTO;
using Project.Domain.ValueObjects;

namespace Project.Application.Services;

/// <summary>Lựa chọn của câu đã chốt bị thay đổi khi lưu nháp (To-be T6, QT6-3 a).</summary>
public sealed class PracticeQuestionLockedException : Exception
{
    public PracticeQuestionLockedException() : base("PRACTICE_QUESTION_LOCKED") { }
}

/// <summary>To-be T16: câu điền ngắn có Text (bài làm) và AcceptedAnswers (đáp án chấp nhận); loại 1–3 để null.</summary>
public sealed record PracticeCheckResult(Guid QuestionId, IReadOnlyList<Guid> SelectedAnswerIds, bool IsCorrect,
    IReadOnlyList<Guid> CorrectAnswerIds, string? Explanation, string? Text = null, IReadOnlyList<string>? AcceptedAnswers = null,
    IReadOnlyList<AttemptItemDto>? Items = null, IReadOnlyList<AttemptItemDto>? CorrectItems = null,
    // T21: tỉ lệ điểm 0–1 của câu (chấm từng phần với câu nhiều mệnh đề / ghép cặp); IsCorrect = đúng hoàn toàn
    decimal ScoreFraction = 0m,
    // T24 (Q24-5 a): hiểu sai của phương án SAI đã chọn (chỉ sau khi chốt câu); controller gắn từ DB
    IReadOnlyList<OptionMisconceptionHint>? Misconceptions = null,
    // T27 (Q27-6 a): lời giải phương án đúng + phương án sai đã chọn (snapshot v9; cũ hơn → rỗng)
    IReadOnlyList<OptionExplanationHint>? OptionExplanations = null);

/// <summary>To-be T24: hiểu sai gắn với một phương án (Id phương án trong snapshot).</summary>
public sealed record OptionMisconceptionHint(Guid OptionId, int Id, string Name, string? Description);

/// <summary>
/// To-be T6: chế độ "kiểm tra từng câu" — hàm thuần, không DB. Câu đã chốt giữ nguyên lựa chọn đến khi nộp;
/// kết quả câu đã chốt tính lại từ snapshot + nháp (không lưu đáp án ở chỗ khác).
/// </summary>
public static class PracticeCheck
{
    /// <summary>Đúng khi chọn đủ và chỉ các đáp án đúng (tất cả-hoặc-không, Q3).</summary>
    public static PracticeCheckResult Result(AttemptQuestionSnapshot question, IReadOnlyList<Guid> selected) =>
        Result(question, new AttemptAnswerDto(question.Id, selected));

    /// <summary>T16: cùng quy tắc với điểm (<see cref="AnswerGrading"/>), gồm câu điền ngắn.</summary>
    public static PracticeCheckResult Result(AttemptQuestionSnapshot question, AttemptAnswerDto answer, bool partial = false)
    {
        var shortAnswer = AnswerGrading.IsShortAnswer(question);
        var correct = shortAnswer || AnswerGrading.HasItems(question) ? Array.Empty<Guid>() : question.Options.Where(x => x.IsCorrect).Select(x => x.Id).ToArray();
        return new PracticeCheckResult(question.Id, answer.SelectedAnswerIds, AnswerGrading.IsCorrect(question, answer),
            Array.AsReadOnly(correct), question.Explanation,
            shortAnswer ? answer.Text : null, shortAnswer ? AnswerGrading.AcceptedAnswers(question) : null,
            // T17: ghép cặp / nhiều mệnh đề — câu trả lời từng mục và đáp án đúng từng mục (sau khi chốt)
            AnswerGrading.HasItems(question) ? answer.Items ?? [] : null, AnswerGrading.CorrectItems(question),
            AnswerGrading.ScoreFraction(question, answer, partial), null,
            OptionExplanations.VisibleList(question, answer.SelectedAnswerIds.ToHashSet()));
    }

    /// <summary>Kết quả các câu đã chốt theo thứ tự snapshot (cho GET phiên perQuestion).</summary>
    public static IReadOnlyList<PracticeCheckResult> Results(AttemptSnapshot snapshot, IReadOnlyList<AttemptAnswerDto> draft,
        IReadOnlyCollection<Guid> checkedIds)
    {
        var answers = draft.ToDictionary(x => x.QuestionId);
        return Array.AsReadOnly(snapshot.Questions.Where(x => checkedIds.Contains(x.Id))
            .Select(x => Result(x, answers.TryGetValue(x.Id, out var a) ? a : new AttemptAnswerDto(x.Id, Array.Empty<Guid>()),
                ScoringPolicies.IsPartial(snapshot))).ToArray());
    }

    /// <summary>
    /// Chốt một câu với lựa chọn gửi kèm: thay lựa chọn của câu đó trong nháp (kiểm bằng ValidateDraft), thêm vào danh sách chốt.
    /// Câu không thuộc phiên / lựa chọn sai / trống → ArgumentException. Câu đã chốt → không gọi hàm này (trả kết quả cũ).
    /// T16: câu điền ngắn gửi <paramref name="text"/> (không chọn đáp án).
    /// </summary>
    public static (IReadOnlyList<AttemptAnswerDto> Draft, IReadOnlyList<Guid> Checked) Apply(AttemptSnapshot snapshot,
        IReadOnlyList<AttemptAnswerDto> draft, IReadOnlyList<Guid> checkedIds, Guid questionId, IReadOnlyList<Guid>? selected,
        string? text = null, IReadOnlyList<AttemptItemDto>? items = null, int? confidence = null, bool cbm = false)
    {
        var question = snapshot.Questions.FirstOrDefault(x => x.Id == questionId) ?? throw new ArgumentException("Câu hỏi không thuộc phiên.");
        if (checkedIds.Contains(questionId)) throw new ArgumentException("Câu hỏi đã được kiểm tra.");
        // T21: giữ thời gian làm câu đã lưu của chính câu này
        var answer = new AttemptAnswerDto(questionId, selected ?? Array.Empty<Guid>(), text, items,
            draft.FirstOrDefault(x => x.QuestionId == questionId)?.TimeMs, cbm ? confidence : null);
        // To-be T23 (Q23-8 a): phiên CBM phải chọn độ chắc chắn trước khi kiểm tra
        if (cbm && confidence is not (>= 1 and <= 3)) throw new ArgumentException("Hãy chọn độ chắc chắn trước khi kiểm tra.");
        if (!AnswerGrading.IsAnswered(question, answer))
            throw new ArgumentException(AnswerGrading.IsShortAnswer(question) ? "Hãy nhập câu trả lời trước khi kiểm tra." : "Hãy chọn đáp án trước khi kiểm tra.");
        // T21: câu chưa trả lời nhưng đã có thời gian làm câu vẫn được giữ trong nháp
        var next = draft.Where(x => x.QuestionId != questionId &&
            (x.SelectedAnswerIds.Count > 0 || !string.IsNullOrWhiteSpace(x.Text) || x.Items is { Count: > 0 } || x.TimeMs != null)).ToList();
        next.Add(answer);
        var validated = AttemptSnapshotFactory.ValidateDraft(snapshot, next, cbm);
        return (validated, Array.AsReadOnly(checkedIds.Append(questionId).ToArray()));
    }

    /// <summary>
    /// Lưu nháp có câu đã chốt (thay toàn bộ như T5): câu đã chốt bị bỏ qua trong payload → giữ lựa chọn cũ;
    /// payload gửi lựa chọn khác → PracticeQuestionLockedException. Lỗi lựa chọn khác → ArgumentException.
    /// </summary>
    public static IReadOnlyList<AttemptAnswerDto> Merge(AttemptSnapshot snapshot, IReadOnlyList<AttemptAnswerDto> current,
        IReadOnlyCollection<Guid> checkedIds, IReadOnlyList<AttemptAnswerDto>? incoming, bool cbm = false)
    {
        var validated = AttemptSnapshotFactory.ValidateDraft(snapshot, incoming, cbm);
        if (checkedIds.Count == 0) return validated;
        var locked = current.Where(x => checkedIds.Contains(x.QuestionId)).ToDictionary(x => x.QuestionId);
        var canonical = validated.ToDictionary(x => x.QuestionId);
        foreach (var answer in incoming!)
            if (locked.TryGetValue(answer.QuestionId, out var kept) &&
                (!canonical[answer.QuestionId].SelectedAnswerIds.ToHashSet().SetEquals(kept.SelectedAnswerIds) ||
                 (canonical[answer.QuestionId].Text ?? "") != (kept.Text ?? "") ||
                 !SameItems(canonical[answer.QuestionId].Items, kept.Items)))
                throw new PracticeQuestionLockedException();
        // T21: câu đã chốt giữ lựa chọn cũ nhưng vẫn nhận thời gian làm câu mới
        return Array.AsReadOnly(validated.Select(x => locked.TryGetValue(x.QuestionId, out var kept) ? kept with { TimeMs = x.TimeMs ?? kept.TimeMs } : x).ToArray());
    }

    // T17: so câu trả lời từng mục (đã chuẩn hóa thứ tự bởi ValidateDraft)
    private static bool SameItems(IReadOnlyList<AttemptItemDto>? a, IReadOnlyList<AttemptItemDto>? b) =>
        (a ?? []).SequenceEqual(b ?? []);
}
