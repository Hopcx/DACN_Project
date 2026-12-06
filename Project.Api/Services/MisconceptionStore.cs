using Microsoft.EntityFrameworkCore;
using Project.Application.Common;
using Project.Application.Exceptions;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

public sealed record MisconceptionRequest(int? SubjectId, int? ChapterId, string? Name, string? Description, byte? Status);
public sealed record MisconceptionView(int Id, int SubjectId, int? ChapterId, string? ChapterName, string Name, string? Description,
    byte Status, int OptionCount);

public sealed record AnswerMisconceptionInput(int AnswerId, int? MisconceptionId);
public sealed record AnswerMisconceptionsRequest(IReadOnlyList<AnswerMisconceptionInput>? Links);
public sealed record AnswerMisconceptionOption(int AnswerId, string Content, bool IsCorrect, bool Linkable, int? MisconceptionId,
    string? MisconceptionName, byte? MisconceptionStatus);
public sealed record AnswerMisconceptionsView(int QuestionId, int SubjectId, int QuestionTypeId, bool LinkableType, bool UsedInExam,
    IReadOnlyList<AnswerMisconceptionOption> Options);

/// <summary>
/// To-be T24 (Q24-1/2/3 a): danh mục hiểu sai theo môn và liên kết phương án sai → hiểu sai.
/// Tên trùng sau chuẩn hóa (TagName.Normalize) trong cùng môn → 409. Xóa: chưa dùng thì xóa hẳn, đang dùng thì ẩn (255).
/// Liên kết sửa được cả với câu đã dùng trong đề (không đổi điểm).
/// </summary>
public sealed class MisconceptionStore
{
    private readonly ProjectDACNDbContext _db;
    public MisconceptionStore(ProjectDACNDbContext db) => _db = db;

    public async Task<List<MisconceptionView>> ListAsync(int subjectId, int? chapterId, string? textSearch, bool includeHidden)
    {
        var query = _db.Misconceptions.AsNoTracking().Where(x => x.SubjectId == subjectId);
        if (!includeHidden) query = query.Where(x => x.Status != 255);
        if (chapterId != null) query = query.Where(x => x.ChapterId == chapterId);
        var needle = TagName.Normalize(textSearch);
        if (needle.Length > 0) query = query.Where(x => x.NormalizedName.Contains(needle));
        return await query.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new MisconceptionView(x.Id, x.SubjectId, x.ChapterId,
                _db.Chapters.Where(c => c.Id == x.ChapterId).Select(c => c.Name).FirstOrDefault(),
                x.Name, x.Description, x.Status, _db.AnswerMisconceptions.Count(l => l.MisconceptionId == x.Id)))
            .ToListAsync();
    }

    public async Task<MisconceptionView> CreateAsync(MisconceptionRequest request, Guid? actor)
    {
        if (request.SubjectId is not > 0 || !await _db.Subjects.AnyAsync(x => x.Id == request.SubjectId && x.Status == 1))
            throw new BadRequestException("Môn học không tồn tại hoặc đã ngừng.");
        var subjectId = request.SubjectId.Value;
        var (name, normalized, description) = Validate(request);
        if (request.Status is not null and not 1 and not 0) throw new BadRequestException("Trạng thái chỉ nhận 0 hoặc 1.");
        await EnsureChapterAsync(subjectId, request.ChapterId);
        await EnsureUniqueAsync(subjectId, normalized, null);
        var row = new Misconception
        {
            SubjectId = subjectId, ChapterId = request.ChapterId, Name = name, NormalizedName = normalized, Description = description,
            Status = request.Status ?? 1, CreatedBy = actor, CreatedAt = DateTime.UtcNow
        };
        _db.Misconceptions.Add(row);
        await SaveAsync(subjectId, normalized);
        return (await GetAsync(row.Id))!;
    }

    public async Task<MisconceptionView?> UpdateAsync(int id, MisconceptionRequest request, Guid? actor)
    {
        var row = await _db.Misconceptions.FirstOrDefaultAsync(x => x.Id == id);
        if (row == null) return null;
        if (request.SubjectId != null && request.SubjectId != row.SubjectId)
            throw new BadRequestException("Không đổi được môn của hiểu sai.");
        var (name, normalized, description) = Validate(request);
        // Gửi status 0/1 để tạm ngừng/hiện lại (kể cả hiểu sai đã ẩn); không gửi thì giữ trạng thái hiện tại
        if (request.Status is not null and not 1 and not 0) throw new BadRequestException("Trạng thái chỉ nhận 0 hoặc 1.");
        await EnsureChapterAsync(row.SubjectId, request.ChapterId, row.ChapterId);
        await EnsureUniqueAsync(row.SubjectId, normalized, id);
        row.Name = name; row.NormalizedName = normalized; row.Description = description; row.ChapterId = request.ChapterId;
        row.Status = request.Status ?? row.Status; row.UpdatedBy = actor; row.UpdatedAt = DateTime.UtcNow;
        await SaveAsync(row.SubjectId, normalized);
        return await GetAsync(id);
    }

    /// <returns>null: không tồn tại/đã ẩn; "deleted": xóa hẳn (chưa dùng); "hidden": đang được phương án hoặc sổ lỗi dùng nên ẩn.</returns>
    public async Task<string?> RemoveAsync(int id, Guid? actor)
    {
        var row = await _db.Misconceptions.FirstOrDefaultAsync(x => x.Id == id && x.Status != 255);
        if (row == null) return null;
        var used = await _db.AnswerMisconceptions.AnyAsync(x => x.MisconceptionId == id) ||
            await _db.ReviewCards.AnyAsync(x => x.LastMisconceptionId == id);
        if (used)
        {
            row.Status = 255; row.UpdatedBy = actor; row.UpdatedAt = DateTime.UtcNow;
        }
        else _db.Misconceptions.Remove(row);
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (!used && ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 547 })
        {
            // Vừa có phương án gắn vào (đua) → ẩn thay vì xóa
            _db.ChangeTracker.Clear();
            var again = await _db.Misconceptions.FirstAsync(x => x.Id == id);
            again.Status = 255; again.UpdatedBy = actor; again.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return "hidden";
        }
        return used ? "hidden" : "deleted";
    }

    public Task<MisconceptionView?> GetAsync(int id) => _db.Misconceptions.AsNoTracking().Where(x => x.Id == id)
        .Select(x => new MisconceptionView(x.Id, x.SubjectId, x.ChapterId,
            _db.Chapters.Where(c => c.Id == x.ChapterId).Select(c => c.Name).FirstOrDefault(),
            x.Name, x.Description, x.Status, _db.AnswerMisconceptions.Count(l => l.MisconceptionId == x.Id)))
        .FirstOrDefaultAsync();

    // ===== Liên kết phương án → hiểu sai =====

    public async Task<AnswerMisconceptionsView?> GetLinksAsync(int questionId)
    {
        var question = await _db.Questions.AsNoTracking().Where(x => x.Id == questionId && x.Status != 255)
            .Select(x => new { x.Id, x.SubjectId, x.QuestionTypeId }).FirstOrDefaultAsync();
        if (question == null) return null;
        var linkableType = MisconceptionReport.IsLinkableType(question.QuestionTypeId);
        var options = await _db.Answers.AsNoTracking().Where(x => x.QuestionId == questionId).OrderBy(x => x.Id)
            .Select(x => new
            {
                x.Id, x.Content, x.IsCorrect,
                Link = _db.AnswerMisconceptions.Where(l => l.AnswerId == x.Id)
                    .Select(l => new { l.MisconceptionId, l.Misconception.Name, l.Misconception.Status }).FirstOrDefault()
            }).ToListAsync();
        var used = await _db.ExamDetailQuestions.AnyAsync(x => x.QuestionId == questionId);
        return new AnswerMisconceptionsView(question.Id, question.SubjectId, question.QuestionTypeId, linkableType, used,
            options.Select(x => new AnswerMisconceptionOption(x.Id, x.Content, x.IsCorrect,
                MisconceptionReport.IsLinkable(question.QuestionTypeId, x.IsCorrect),
                x.Link?.MisconceptionId, x.Link?.Name, x.Link?.Status)).ToList());
    }

    /// <summary>
    /// Thay toàn bộ liên kết của câu: phương án không có trong danh sách (hoặc MisconceptionId null) bị gỡ.
    /// Chỉ phương án SAI của câu loại 1–3; hiểu sai phải cùng môn và đang hoạt động (giữ nguyên liên kết cũ tới hiểu sai đã tạm ngừng/ẩn thì được).
    /// </summary>
    /// <returns>null khi câu không tồn tại; số liên kết sau khi lưu.</returns>
    public async Task<(AnswerMisconceptionsView View, int Added, int Removed)?> SetLinksAsync(int questionId, AnswerMisconceptionsRequest request, Guid? actor)
    {
        var inputs = request.Links ?? [];
        if (inputs.Count > 50) throw new BadRequestException("Quá nhiều phương án.");
        if (inputs.GroupBy(x => x.AnswerId).Any(g => g.Count() > 1)) throw new BadRequestException("Một phương án chỉ gắn một hiểu sai.");
        var question = await _db.Questions.AsNoTracking().Where(x => x.Id == questionId && x.Status != 255)
            .Select(x => new { x.Id, x.SubjectId, x.QuestionTypeId }).FirstOrDefaultAsync();
        if (question == null) return null;
        var answers = await _db.Answers.AsNoTracking().Where(x => x.QuestionId == questionId)
            .Select(x => new { x.Id, x.IsCorrect }).ToDictionaryAsync(x => x.Id, x => x.IsCorrect);
        var wanted = inputs.Where(x => x.MisconceptionId != null).ToDictionary(x => x.AnswerId, x => x.MisconceptionId!.Value);
        foreach (var input in inputs)
            if (!answers.ContainsKey(input.AnswerId)) throw new BadRequestException($"Phương án #{input.AnswerId} không thuộc câu này.");
        if (wanted.Count > 0 && !MisconceptionReport.IsLinkableType(question.QuestionTypeId))
            throw new BadRequestException("Chỉ gắn hiểu sai cho câu Đúng/Sai, Một đáp án, Nhiều đáp án.");
        foreach (var (answerId, _) in wanted)
            if (answers[answerId]) throw new BadRequestException($"Phương án #{answerId} là đáp án đúng, không gắn hiểu sai.");

        // Review T24 #1/#4: đọc liên kết + trạng thái hiểu sai và ghi trong một transaction Serializable — gỡ/đổi/thêm cùng commit
        // (lỗi giữa chừng không để lại nửa chừng); ẩn/xóa hiểu sai song song phải chờ commit này (deadlock → 409 qua DeadlockAsConflict).
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var existing = await _db.AnswerMisconceptions.Where(x => answers.Keys.Contains(x.AnswerId)).ToListAsync();
        var current = existing.ToDictionary(x => x.AnswerId, x => x.MisconceptionId);
        var ids = wanted.Values.Distinct().ToList();
        var misconceptions = await _db.Misconceptions.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.SubjectId, x.Status }).ToDictionaryAsync(x => x.Id);
        foreach (var (answerId, misconceptionId) in wanted)
        {
            if (!misconceptions.TryGetValue(misconceptionId, out var m) || m.SubjectId != question.SubjectId)
                throw new BadRequestException($"Hiểu sai #{misconceptionId} không tồn tại hoặc không thuộc môn của câu.");
            var unchanged = current.TryGetValue(answerId, out var was) && was == misconceptionId;
            if (m.Status != 1 && !unchanged) throw new BadRequestException($"Hiểu sai #{misconceptionId} đang tạm ngừng hoặc đã ẩn.");
        }

        int added = 0, removed = 0;
        var now = DateTime.UtcNow;
        foreach (var link in existing)
        {
            if (!wanted.TryGetValue(link.AnswerId, out var next)) { _db.AnswerMisconceptions.Remove(link); removed++; continue; }
            if (next == link.MisconceptionId) continue;
            // Đổi hiểu sai của phương án: sửa tại chỗ (khóa là AnswerId) — tính là gỡ 1 + thêm 1 cho audit
            link.MisconceptionId = next; link.CreatedBy = actor; link.CreatedAt = now;
            removed++; added++;
        }
        foreach (var (answerId, misconceptionId) in wanted)
        {
            if (current.ContainsKey(answerId)) continue;
            _db.AnswerMisconceptions.Add(new AnswerMisconception { AnswerId = answerId, MisconceptionId = misconceptionId, CreatedBy = actor, CreatedAt = now });
            added++;
        }
        try { await _db.SaveChangesAsync(); await tx.CommitAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 547 or 2601 or 2627 })
        {
            // Phương án vừa bị xóa (câu được sửa) hoặc gắn song song → báo xung đột, gửi lại sau khi tải lại
            throw new ConflictException("Phương án của câu vừa thay đổi; tải lại rồi thử lại.");
        }
        return ((await GetLinksAsync(questionId))!, added, removed);
    }

    private static (string Name, string Normalized, string? Description) Validate(MisconceptionRequest request)
    {
        var name = TagName.Clean(request.Name);
        if (name.Length is < 1 or > MisconceptionReport.NameMaxLength)
            throw new BadRequestException($"Tên hiểu sai phải có từ 1 đến {MisconceptionReport.NameMaxLength} ký tự.");
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (description is { Length: > MisconceptionReport.DescriptionMaxLength })
            throw new BadRequestException($"Mô tả tối đa {MisconceptionReport.DescriptionMaxLength} ký tự.");
        return (name, TagName.Normalize(name), description);
    }

    // Chương phải thuộc môn và đang hoạt động (giữ nguyên chương cũ đã ẩn thì được)
    private async Task EnsureChapterAsync(int subjectId, int? chapterId, int? currentChapterId = null)
    {
        if (chapterId == null) return;
        var chapter = await _db.Chapters.AsNoTracking().Where(x => x.Id == chapterId).Select(x => new { x.SubjectId, x.Status }).FirstOrDefaultAsync();
        if (chapter == null || chapter.SubjectId != subjectId || chapter.Status != 1 && chapterId != currentChapterId)
            throw new BadRequestException("Chương không tồn tại, đã ẩn hoặc không thuộc môn.");
    }

    private async Task EnsureUniqueAsync(int subjectId, string normalized, int? exceptId)
    {
        var existing = await _db.Misconceptions.AsNoTracking()
            .Where(x => x.SubjectId == subjectId && x.NormalizedName == normalized && x.Id != exceptId)
            .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        if (existing.HasValue) throw new ConflictException($"Hiểu sai đã tồn tại trong môn (id {existing.Value}).");
    }

    private async Task SaveAsync(int subjectId, string normalized)
    {
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            _db.ChangeTracker.Clear();
            var id = await _db.Misconceptions.AsNoTracking().Where(x => x.SubjectId == subjectId && x.NormalizedName == normalized)
                .Select(x => x.Id).FirstOrDefaultAsync();
            throw new ConflictException($"Hiểu sai đã tồn tại trong môn (id {id}).");
        }
    }
}

/// <summary>To-be T24 (Q24-5 a): gợi ý hiểu sai cho học viên — chỉ khi đã được xem đáp án, chỉ phương án SAI đã chọn, chỉ hiểu sai đang hoạt động.</summary>
public static class MisconceptionHints
{
    /// <summary>Id đáp án gốc → hiểu sai (đang hoạt động).</summary>
    public static async Task<Dictionary<int, MisconceptionHint>> ForAnswersAsync(ProjectDACNDbContext db, IEnumerable<int> sourceAnswerIds,
        CancellationToken ct = default)
    {
        var ids = sourceAnswerIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        return await db.AnswerMisconceptions.AsNoTracking().Where(x => ids.Contains(x.AnswerId) && x.Misconception.Status == 1)
            .Select(x => new { x.AnswerId, x.Misconception.Id, x.Misconception.Name, x.Misconception.Description })
            .ToDictionaryAsync(x => x.AnswerId, x => new MisconceptionHint(x.Id, x.Name, x.Description), ct);
    }

    /// <summary>Id đáp án gốc của các phương án SAI đã chọn (câu loại 1–3) trong snapshot.</summary>
    public static IEnumerable<int> SelectedWrong(Project.Domain.ValueObjects.AttemptQuestionSnapshot question, IEnumerable<Guid> selected)
    {
        if (!MisconceptionReport.IsLinkableType(question.QuestionTypeId)) yield break;
        var set = selected.ToHashSet();
        foreach (var option in question.Options)
            if (!option.IsCorrect && set.Contains(option.Id)) yield return option.SourceAnswerId;
    }

    /// <summary>Gợi ý của một phương án (null nếu không phải phương án sai đã chọn hoặc không có hiểu sai).</summary>
    public static MisconceptionHint? For(Project.Domain.ValueObjects.AttemptQuestionSnapshot question,
        Project.Domain.ValueObjects.AttemptOptionSnapshot option, IReadOnlyCollection<Guid> selected, IReadOnlyDictionary<int, MisconceptionHint> hints) =>
        MisconceptionReport.IsLinkableType(question.QuestionTypeId) && !option.IsCorrect && selected.Contains(option.Id)
            ? hints.GetValueOrDefault(option.SourceAnswerId) : null;
}
