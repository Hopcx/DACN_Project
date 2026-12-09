using System.Data;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Project.Application.DTOs.ExamDetailDTO;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Infrastructure.Persistence;

namespace Project.Api.Services;

/// <summary>Lỗi nghiệp vụ ma trận đề: HTTP status + thông điệp có tiền tố mã (vd. "BLUEPRINT_TOTAL: …").</summary>
public sealed class BlueprintException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed record BlueprintCellDto(int? ChapterId, int QuestionLevelId, int Count);
public sealed record BlueprintSaveRequest(IReadOnlyList<BlueprintCellDto>? Cells, decimal? TargetP, int? ExposureDays, bool? AllowExposed,
    int? VariantCount, int? MaxOverlapPercent);
public sealed record BlueprintView(int ExamId, int SubjectId, int NumberOfQuestions, byte ExamStatus, bool Exists,
    IReadOnlyList<BlueprintCellDto> Cells, decimal? TargetP, int ExposureDays, bool AllowExposed, int VariantCount, int? MaxOverlapPercent,
    DateTime? UpdatedAtUtc);

public sealed record BlueprintNamed(int Id, string Name);
/// <summary>Một ô của lưới khả dụng: Available = số câu dùng được (câu lẻ + đoạn đủ câu con khớp ô), Exposed / WithData trong số đó.</summary>
public sealed record BlueprintCellStat(int? ChapterId, int QuestionLevelId, int Available, int Exposed, int WithData, decimal? MeanP);
public sealed record BlueprintCellsView(int ExamId, int SubjectId, int ExposureDays, IReadOnlyList<BlueprintNamed> Chapters,
    IReadOnlyList<BlueprintNamed> Levels, IReadOnlyList<BlueprintCellStat> Cells, int MinAnswers);

public sealed record BlueprintQuestionView(int Id, string Content, int? ChapterId, int? LevelId, int? GroupId, int GroupOrder,
    decimal P, bool HasData, bool Exposed, DateTime? LastExposedUtc, bool AiOrigin);
public sealed record BlueprintVariantView(int Index, string SuggestedCode, IReadOnlyList<int> QuestionIds, IReadOnlyList<IReadOnlyList<int>> Cells,
    decimal MeanP, decimal DataShare, IReadOnlyList<int> ExposedIds);
public sealed record BlueprintShortageView(int? ChapterId, string? ChapterName, int QuestionLevelId, string? LevelName, int Available, int Needed);
public sealed record BlueprintPreviewView(int Seed, decimal TargetP, decimal PSpread, decimal MaxPSpread, IReadOnlyList<string> Warnings,
    IReadOnlyList<BlueprintVariantView> Variants, IReadOnlyList<BlueprintShortageView> Shortages, IReadOnlyList<BlueprintOverlap> Overlaps,
    IReadOnlyList<BlueprintCellDto> BlueprintCells, IReadOnlyList<BlueprintQuestionView> Candidates, bool CandidatesTruncated);

public sealed record BlueprintVariantInput(string? Code, IReadOnlyList<int>? QuestionIds);
public sealed record BlueprintCreateRequest(IReadOnlyList<BlueprintVariantInput>? Variants);

/// <summary>
/// To-be T29 (Q29-2…8 a): ma trận đề chương × mức độ cho một bài thi, lưới câu khả dụng, xem trước (không ghi) và tạo mã đề.
/// - p dùng để cân bằng: thực nghiệm (≥ ItemAnalysis:MinAnswers lượt thi) hoặc ước lượng theo mức độ (Q29-4 a).
/// - Câu đã lộ: nằm trong lượt thi (bài thi, không tính luyện tập / thi thử) nộp trong ExposureDays ngày gần nhất (Q29-5 a).
/// - Tạo mã đề đi qua <see cref="ExamVariantStore"/> (giữ mọi kiểm tra cũ) trong một transaction; mã đề ở trạng thái 2 (nháp).
/// </summary>
public sealed class ExamBlueprintService
{
    public const int MaxCandidates = 3000;
    private readonly ProjectDACNDbContext _db;
    private readonly ItemAnalysisQuery _items;
    private readonly ItemAnalysisOptions _itemOptions;
    private readonly Project.Application.Interfaces.Services.IExamVariantService _variants;

    public ExamBlueprintService(ProjectDACNDbContext db, ItemAnalysisQuery items, ItemAnalysisOptions itemOptions,
        Project.Application.Interfaces.Services.IExamVariantService variants)
    { _db = db; _items = items; _itemOptions = itemOptions; _variants = variants; }

    private async Task<Exam> ExamAsync(int examId) =>
        await _db.Exams.AsNoTracking().FirstOrDefaultAsync(x => x.Id == examId && x.Status != 255)
            ?? throw new BlueprintException(404, "EXAM_NOT_FOUND: bài thi không tồn tại.");

    private static BlueprintView View(Exam exam, ExamBlueprint? b) => b == null
        ? new BlueprintView(exam.Id, exam.SubjectId, exam.NumberOfQuestions, exam.Status, false, [], null, 365, false, 1, null, null)
        : new BlueprintView(exam.Id, exam.SubjectId, exam.NumberOfQuestions, exam.Status, true,
            BlueprintRules.Deserialize(b.CellsJson).Select(c => new BlueprintCellDto(c.ChapterId, c.QuestionLevelId, c.Count)).ToList(),
            b.TargetP, b.ExposureDays, b.AllowExposed, b.VariantCount, b.MaxOverlapPercent,
            DateTime.SpecifyKind(b.UpdatedAtUtc ?? b.CreatedAtUtc, DateTimeKind.Utc));

    public async Task<BlueprintView> GetAsync(int examId)
    {
        var exam = await ExamAsync(examId);
        return View(exam, await _db.ExamBlueprints.AsNoTracking().FirstOrDefaultAsync(x => x.ExamId == examId));
    }

    public async Task<BlueprintView> SaveAsync(int examId, BlueprintSaveRequest? request, Guid actor)
    {
        if (request == null) throw new BlueprintException(400, "BLUEPRINT_INVALID: thiếu dữ liệu ma trận.");
        if (request.TargetP is < 0 or > 1) throw new BlueprintException(400, "BLUEPRINT_INVALID: p mục tiêu phải từ 0 đến 1.");
        if (request.ExposureDays is < 0 or > 3650) throw new BlueprintException(400, "BLUEPRINT_INVALID: số ngày lộ đề từ 0 đến 3650.");
        if (request.VariantCount is < 1 or > BlueprintRules.MaxVariants)
            throw new BlueprintException(400, $"BLUEPRINT_INVALID: số mã đề từ 1 đến {BlueprintRules.MaxVariants}.");
        if (request.MaxOverlapPercent is < 0 or > 100) throw new BlueprintException(400, "BLUEPRINT_INVALID: % trùng tối đa từ 0 đến 100.");
        var cells = request.Cells?.Select(c => c == null ? null! : new BlueprintCell(c.ChapterId, c.QuestionLevelId, c.Count)).ToList();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var exam = await _db.Exams.FirstOrDefaultAsync(x => x.Id == examId && x.Status != 255)
            ?? throw new BlueprintException(404, "EXAM_NOT_FOUND: bài thi không tồn tại.");
        if (exam.Status == 1) throw new BlueprintException(409, "BLUEPRINT_LOCKED: bài thi đã công khai; không sửa ma trận.");
        var problem = BlueprintRules.Validate(cells, exam.NumberOfQuestions);
        if (problem != null) throw new BlueprintException(400, problem);
        var chapterIds = cells!.Where(c => c.ChapterId != null).Select(c => c.ChapterId!.Value).Distinct().ToList();
        var okChapters = await _db.Chapters.CountAsync(c => chapterIds.Contains(c.Id) && c.SubjectId == exam.SubjectId && c.Status != 255);
        if (okChapters != chapterIds.Count) throw new BlueprintException(400, "BLUEPRINT_INVALID: chương không thuộc môn của bài thi hoặc đã bị ẩn.");
        var levelIds = cells!.Select(c => c.QuestionLevelId).Distinct().ToList();
        if (await _db.QuestionLevels.CountAsync(l => levelIds.Contains(l.Id) && l.Status == true) != levelIds.Count)
            throw new BlueprintException(400, "BLUEPRINT_INVALID: mức độ không tồn tại hoặc đã ngừng.");

        var row = await _db.ExamBlueprints.FirstOrDefaultAsync(x => x.ExamId == examId);
        var now = DateTime.UtcNow;
        if (row == null)
        {
            row = new ExamBlueprint { ExamId = examId, CreatedBy = actor, CreatedAtUtc = now };
            _db.ExamBlueprints.Add(row);
        }
        else { row.UpdatedBy = actor; row.UpdatedAtUtc = now; }
        row.CellsJson = BlueprintRules.Serialize(cells!);
        row.TargetP = request.TargetP is null ? null : Math.Round(request.TargetP.Value, 3);
        row.ExposureDays = request.ExposureDays ?? 365;
        row.AllowExposed = request.AllowExposed ?? false;
        row.VariantCount = request.VariantCount ?? 1;
        row.MaxOverlapPercent = request.MaxOverlapPercent;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return View(exam, row);
    }

    private sealed record Loaded(List<BlueprintCandidate> Candidates, Dictionary<int, int> GroupSizes, Dictionary<int, string> Contents,
        HashSet<int> Ai);

    /// <summary>Ứng viên của môn: câu đang hoạt động, có mức độ; câu con chỉ khi đoạn đang hoạt động và không có câu con bị ẩn (như T18).</summary>
    private async Task<Loaded> LoadCandidatesAsync(int subjectId, int exposureDays, CancellationToken ct)
    {
        var groupSizes = await _db.Questions.AsNoTracking()
            .Where(x => x.SubjectId == subjectId && x.GroupId != null && x.Status != 255 && _db.QuestionGroups.Any(g => g.Id == x.GroupId && g.Status == 1))
            .GroupBy(x => x.GroupId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var questions = await _db.Questions.AsNoTracking()
            .Where(x => x.SubjectId == subjectId && x.Status == 1 && x.QuestionLevelId != null && (x.GroupId == null ||
                (x.Group!.Status == 1 && !x.Group.Questions.Any(c => c.Status != 1 && c.Status != 255))))
            .Select(x => new { x.Id, x.ChapterId, x.QuestionLevelId, x.GroupId, x.GroupOrder, x.Content }).ToListAsync(ct);
        var stats = (await _items.SubjectStatsAsync(subjectId, ct)).ToDictionary(x => x.QuestionId);
        var cutoff = DateTime.UtcNow.AddDays(-exposureDays);
        var exposure = exposureDays <= 0 ? new()
            : await _db.QuestionOutcomes.AsNoTracking()
                .Where(o => o.SourceKind == "exam" && o.SubjectId == subjectId && o.FinishedAtUtc >= cutoff &&
                    _db.ExamAttempts.Any(a => a.Id == o.SourceId && a.Submission != null))
                .GroupBy(o => o.SourceQuestionId)
                .Select(g => new { g.Key, Last = g.Max(o => o.FinishedAtUtc), Count = g.Select(o => o.SourceId).Distinct().Count() })
                .ToDictionaryAsync(x => x.Key, ct);
        bool HasData(int id) => stats.TryGetValue(id, out var s) && s.Answers >= _itemOptions.MinAnswers;
        var levelMeans = BlueprintRules.LevelMeans(questions.Select(q => (q.QuestionLevelId, stats.GetValueOrDefault(q.Id)?.P ?? 0m, HasData(q.Id))));
        var candidates = questions.Select(q =>
        {
            var exposed = exposure.TryGetValue(q.Id, out var e);
            return new BlueprintCandidate(q.Id, q.ChapterId, q.QuestionLevelId, q.GroupId, q.GroupOrder ?? 0,
                HasData(q.Id) ? stats[q.Id].P : levelMeans.GetValueOrDefault(q.QuestionLevelId!.Value, BlueprintRules.DefaultP),
                HasData(q.Id), exposed, exposed ? DateTime.SpecifyKind(e!.Last, DateTimeKind.Utc) : null, exposed ? e!.Count : 0);
        }).OrderBy(x => x.Id).ToList();
        var ai = await _items.AiQuestionIdsAsync(questions.Select(q => q.Id).ToList(), ct);
        return new Loaded(candidates, groupSizes, questions.ToDictionary(q => q.Id, q => q.Content), ai);
    }

    public async Task<BlueprintCellsView> CellsAsync(int examId, int? exposureDays, CancellationToken ct)
    {
        var exam = await ExamAsync(examId);
        var saved = await _db.ExamBlueprints.AsNoTracking().FirstOrDefaultAsync(x => x.ExamId == examId, ct);
        var days = exposureDays ?? saved?.ExposureDays ?? 365;
        if (days is < 0 or > 3650) throw new BlueprintException(400, "BLUEPRINT_INVALID: số ngày lộ đề từ 0 đến 3650.");
        var loaded = await LoadCandidatesAsync(exam.SubjectId, days, ct);
        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SubjectId == exam.SubjectId && c.Status != 255)
            .OrderBy(c => c.Id).Select(c => new BlueprintNamed(c.Id, c.Name)).ToListAsync(ct);
        var levels = await _db.QuestionLevels.AsNoTracking().Where(l => l.Status == true).OrderBy(l => l.Id)
            .Select(l => new BlueprintNamed(l.Id, l.Name)).ToListAsync(ct);
        var stats = new List<BlueprintCellStat>();
        foreach (var chapter in chapters.Select(c => (int?)c.Id).Append(null))
            foreach (var level in levels)
            {
                var cell = new BlueprintCell(chapter, level.Id, 1);
                var units = GroupedSelection.Units(loaded.Candidates.Where(c => BlueprintRules.Matches(cell, c.ChapterId, c.LevelId)),
                    c => c.GroupId, c => c.GroupOrder, loaded.GroupSizes).SelectMany(u => u).ToList();
                if (units.Count == 0 && chapter != null) continue;
                stats.Add(new BlueprintCellStat(chapter, level.Id, units.Count, units.Count(x => x.Exposed), units.Count(x => x.HasData),
                    units.Count == 0 ? null : Math.Round(units.Average(x => x.P), 3)));
            }
        return new BlueprintCellsView(examId, exam.SubjectId, days, chapters, levels, stats, _itemOptions.MinAnswers);
    }

    public async Task<BlueprintPreviewView> PreviewAsync(int examId, int? seed, CancellationToken ct)
    {
        var exam = await ExamAsync(examId);
        var saved = await _db.ExamBlueprints.AsNoTracking().FirstOrDefaultAsync(x => x.ExamId == examId, ct)
            ?? throw new BlueprintException(404, "BLUEPRINT_NOT_FOUND: bài thi chưa có ma trận.");
        var cells = BlueprintRules.Deserialize(saved.CellsJson);
        var problem = BlueprintRules.Validate(cells, exam.NumberOfQuestions);   // số câu của bài thi có thể đã đổi sau khi lưu ma trận
        if (problem != null) throw new BlueprintException(409, problem);
        var loaded = await LoadCandidatesAsync(exam.SubjectId, saved.ExposureDays, ct);
        var usedSeed = seed ?? RandomNumberGenerator.GetInt32(int.MaxValue);
        var plan = BlueprintRules.Plan(cells, loaded.Candidates, loaded.GroupSizes,
            new BlueprintSettings(saved.VariantCount, saved.TargetP, saved.AllowExposed, saved.MaxOverlapPercent, usedSeed,
                ExposureDays: saved.ExposureDays));
        var chapterNames = await _db.Chapters.AsNoTracking().Where(c => c.SubjectId == exam.SubjectId).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var levelNames = await _db.QuestionLevels.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var existing = (await _db.ExamDetails.AsNoTracking().Where(x => x.ExamId == examId && x.Status != 255).Select(x => x.Code).ToListAsync(ct))
            .Where(x => x != null).Select(x => x!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var codes = new List<string>();
        for (var n = 1; codes.Count < plan.Variants.Count; n++)
        {
            var code = $"MD{n:00}";
            if (!existing.Contains(code)) codes.Add(code);
        }
        // Ứng viên khớp ít nhất một ô (để FE đổi câu trong cùng ô) — câu đã chọn luôn có mặt
        var relevant = loaded.Candidates.Where(c => cells.Any(cell => BlueprintRules.Matches(cell, c.ChapterId, c.LevelId))).ToList();
        var chosen = plan.Variants.SelectMany(v => v.QuestionIds).ToHashSet();
        var shown = relevant.Where(c => chosen.Contains(c.Id)).Concat(relevant.Where(c => !chosen.Contains(c.Id)).Take(Math.Max(0, MaxCandidates - chosen.Count)))
            .OrderBy(c => c.Id).ToList();
        return new BlueprintPreviewView(plan.Seed, plan.TargetP, plan.PSpread, BlueprintRules.MaxPSpread, plan.Warnings,
            plan.Variants.Select((v, i) => new BlueprintVariantView(i, codes[i], v.QuestionIds, v.Cells, v.MeanP, v.DataShare, v.ExposedIds)).ToList(),
            plan.Shortages.Select(s => new BlueprintShortageView(s.ChapterId, s.ChapterId == null ? null : chapterNames.GetValueOrDefault(s.ChapterId.Value),
                s.QuestionLevelId, levelNames.GetValueOrDefault(s.QuestionLevelId), s.Available, s.Needed)).ToList(),
            plan.Overlaps, cells.Select(c => new BlueprintCellDto(c.ChapterId, c.QuestionLevelId, c.Count)).ToList(),
            shown.Select(c => new BlueprintQuestionView(c.Id, ClassReportQuery.Shorten(loaded.Contents[c.Id]), c.ChapterId, c.LevelId, c.GroupId,
                c.GroupOrder, c.P, c.HasData, c.Exposed, c.LastExposedUtc, loaded.Ai.Contains(c.Id))).ToList(),
            relevant.Count > shown.Count);
    }

    /// <summary>
    /// Tạo các mã đề (đã xem trước / sửa tay) trong một transaction: mỗi mã đề phải khớp ma trận đã lưu (<see cref="BlueprintRules.CheckVariant"/>)
    /// rồi đi qua <see cref="ExamVariantStore.SaveAsync"/> (mã không trùng, đúng số câu, câu đang hoạt động cùng môn, đoạn nguyên khối).
    /// </summary>
    public async Task<IReadOnlyList<ExamVariantResponseDto>> CreateVariantsAsync(int examId, BlueprintCreateRequest? request, Guid actor)
    {
        var variants = request?.Variants;
        if (variants == null || variants.Count is 0 or > BlueprintRules.MaxVariants)
            throw new BlueprintException(400, $"BLUEPRINT_INVALID: cần 1–{BlueprintRules.MaxVariants} mã đề.");
        if (variants.Any(v => v == null || string.IsNullOrWhiteSpace(v.Code) || v.Code.Trim().Length > 50 || v.QuestionIds == null || v.QuestionIds.Count == 0))
            throw new BlueprintException(400, "BLUEPRINT_INVALID: mỗi mã đề cần mã (≤ 50 ký tự) và danh sách câu.");
        if (variants.Select(v => v.Code!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != variants.Count)
            throw new BlueprintException(400, "BLUEPRINT_INVALID: mã đề bị trùng.");

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var exam = await ExamAsync(examId);
        var saved = await _db.ExamBlueprints.AsNoTracking().FirstOrDefaultAsync(x => x.ExamId == examId)
            ?? throw new BlueprintException(404, "BLUEPRINT_NOT_FOUND: bài thi chưa có ma trận.");
        var cells = BlueprintRules.Deserialize(saved.CellsJson);
        var ids = variants.SelectMany(v => v.QuestionIds!).Distinct().ToList();
        var info = await _db.Questions.AsNoTracking().Where(q => ids.Contains(q.Id))
            .Select(q => new { q.Id, q.ChapterId, q.QuestionLevelId }).ToDictionaryAsync(q => q.Id);
        var results = new List<ExamVariantResponseDto>();
        foreach (var v in variants)
        {
            if (v.QuestionIds!.Any(id => !info.ContainsKey(id))) throw new BlueprintException(400, "BLUEPRINT_MISMATCH: câu hỏi không tồn tại.");
            var problem = BlueprintRules.CheckVariant(cells, v.QuestionIds!.Select(id => (id, info[id].ChapterId, info[id].QuestionLevelId)).ToList());
            if (problem != null) throw new BlueprintException(400, $"{problem} (mã đề {v.Code!.Trim()})");
            try
            {
                results.Add(await _variants.SaveAsync(examId, null,
                    new ExamVariantSaveDto { Code = v.Code!.Trim(), Status = 2, QuestionIds = v.QuestionIds!.ToList(), RandomSelections = [] }, actor));
            }
            catch (ArgumentException e) { throw new BlueprintException(400, $"{e.Message} (mã đề {v.Code!.Trim()})"); }
            catch (KeyNotFoundException e) { throw new BlueprintException(404, e.Message); }
            catch (InvalidOperationException e) { throw new BlueprintException(409, $"{e.Message} (mã đề {v.Code!.Trim()})"); }
        }
        await tx.CommitAsync();
        return results;
    }
}
