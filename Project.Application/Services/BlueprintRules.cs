using System.Text.Json;
using System.Text.Json.Serialization;

namespace Project.Application.Services;

/// <summary>To-be T29: một ô của ma trận đề — chương (null = chương bất kỳ) × mức độ, số câu.</summary>
public sealed record BlueprintCell(int? ChapterId, int QuestionLevelId, int Count);

/// <summary>
/// Câu ứng viên cho bộ chọn: P = độ khó dùng để cân bằng (thực nghiệm nếu HasData, không thì ước lượng theo mức độ).
/// Exposed = đã nằm trong lượt thi đã nộp trong cửa sổ lộ đề; LastExposedUtc / ExposureCount để ưu tiên câu lộ lâu nhất, ít lượt nhất.
/// </summary>
public sealed record BlueprintCandidate(int Id, int? ChapterId, int? LevelId, int? GroupId, int GroupOrder, decimal P, bool HasData,
    bool Exposed, DateTime? LastExposedUtc = null, int ExposureCount = 0);

public sealed record BlueprintSettings(int VariantCount, decimal? TargetP, bool AllowExposed, int? MaxOverlapPercent, int Seed,
    int Iterations = 0, DateTime? NowUtc = null, int ExposureDays = 365);

/// <summary>Ô thiếu câu: Available = số câu dùng được (câu lẻ + đoạn đủ câu con khớp ô), Needed = số câu cần.</summary>
public sealed record BlueprintShortage(int? ChapterId, int QuestionLevelId, int Available, int Needed);

/// <summary>Một mã đề dự kiến: câu theo thứ tự ô (đoạn liền nhau), câu theo từng ô, p trung bình, tỉ lệ câu có dữ liệu thật, câu đã lộ.</summary>
public sealed record BlueprintVariantPlan(IReadOnlyList<int> QuestionIds, IReadOnlyList<IReadOnlyList<int>> Cells, decimal MeanP,
    decimal DataShare, IReadOnlyList<int> ExposedIds);

public sealed record BlueprintOverlap(int A, int B, int Shared, decimal Percent);

/// <summary>Kết quả bộ chọn. Shortages khác rỗng → Variants rỗng (FE gợi ý "AI soạn nháp" cho ô thiếu).</summary>
public sealed record BlueprintPlan(IReadOnlyList<BlueprintVariantPlan> Variants, IReadOnlyList<BlueprintShortage> Shortages, decimal TargetP,
    decimal PSpread, IReadOnlyList<BlueprintOverlap> Overlaps, IReadOnlyList<string> Warnings, int Seed);

/// <summary>
/// To-be T29 (Q29-4/5/6/7 a): bộ chọn câu theo ma trận — hàm thuần, không thư viện ngoài, tái lập được theo Seed.
/// 1) Mỗi mã đề, mỗi ô (ô có chương trước, "chương bất kỳ" sau): ghép đúng số câu từ đơn vị (câu lẻ / cả đoạn dùng chung khớp ô),
///    ưu tiên câu chưa lộ; ô không đủ câu → báo thiếu, không sinh mã đề.
/// 2) Hoán đổi cục bộ (đơn vị cùng kích thước, cùng ô) để giảm: độ lệch p trung bình so với p mục tiêu, số câu trùng giữa các mã đề,
///    và câu đã lộ (lộ gần đây / nhiều lượt phạt nặng hơn). Chỉ nhận bước làm giảm chi phí.
/// </summary>
public static class BlueprintRules
{
    public const int MaxCells = 200;
    public const int MaxVariants = 10;
    public const int MaxCellCount = 500;
    public const decimal MaxPSpread = 0.03m;
    public const decimal DefaultP = 0.5m;
    public const int MaxNoteLength = 2000;

    public const string WarningPSpread = "P_SPREAD";
    public const string WarningExposed = "EXPOSED_USED";
    public const string WarningOverlap = "OVERLAP_LIMIT";

    private const double WeightP = 100, WeightOverlap = 0.01, WeightExposure = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public static string Serialize(IEnumerable<BlueprintCell> cells) =>
        JsonSerializer.Serialize(cells.Select(c => new { chapterId = c.ChapterId, questionLevelId = c.QuestionLevelId, count = c.Count }), Json);

    public static IReadOnlyList<BlueprintCell> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<BlueprintCell>>(json, Json) ?? [];

    /// <summary>Lỗi cấu trúc ma trận (mã + mô tả), null = hợp lệ. Chương/mức độ có tồn tại hay không do người gọi kiểm.</summary>
    public static string? Validate(IReadOnlyList<BlueprintCell>? cells, int numberOfQuestions)
    {
        if (cells == null || cells.Count == 0) return "BLUEPRINT_EMPTY: ma trận cần ít nhất một ô.";
        if (cells.Count > MaxCells) return $"BLUEPRINT_INVALID: tối đa {MaxCells} ô.";
        if (cells.Any(c => c == null || c.Count < 1 || c.Count > MaxCellCount || c.QuestionLevelId < 1 || c.ChapterId is < 1))
            return $"BLUEPRINT_INVALID: mỗi ô cần mức độ, chương (nếu có) là ID dương và số câu từ 1 đến {MaxCellCount}.";
        if (cells.Select(c => (c.ChapterId, c.QuestionLevelId)).Distinct().Count() != cells.Count)
            return "BLUEPRINT_INVALID: hai ô trùng chương và mức độ.";
        var total = cells.Sum(c => (long)c.Count);
        if (total != numberOfQuestions) return $"BLUEPRINT_TOTAL: tổng số câu của ma trận ({total}) phải bằng số câu của bài thi ({numberOfQuestions}).";
        return null;
    }

    public static bool Matches(BlueprintCell cell, int? chapterId, int? levelId) =>
        levelId == cell.QuestionLevelId && (cell.ChapterId == null || chapterId == cell.ChapterId);

    /// <summary>
    /// Mã đề (đã sửa tay) có khớp ma trận không: mỗi ô có chương đủ số câu khớp ô; mỗi mức độ tổng số câu bằng tổng các ô của mức độ;
    /// câu khác chương các ô có chương thì phải có ô "chương bất kỳ" cùng mức độ. Trả lỗi hoặc null.
    /// </summary>
    public static string? CheckVariant(IReadOnlyList<BlueprintCell> cells, IReadOnlyList<(int Id, int? ChapterId, int? LevelId)> questions)
    {
        if (questions.Select(q => q.Id).Distinct().Count() != questions.Count) return "BLUEPRINT_MISMATCH: câu bị chọn trùng.";
        foreach (var q in questions)
            if (!cells.Any(c => Matches(c, q.ChapterId, q.LevelId)))
                return $"BLUEPRINT_MISMATCH: câu #{q.Id} không thuộc ô nào của ma trận.";
        foreach (var level in cells.Select(c => c.QuestionLevelId).Distinct())
        {
            var levelCells = cells.Where(c => c.QuestionLevelId == level).ToList();
            var inLevel = questions.Where(q => q.LevelId == level).ToList();
            if (inLevel.Count != levelCells.Sum(c => c.Count))
                return $"BLUEPRINT_MISMATCH: mức độ #{level} cần {levelCells.Sum(c => c.Count)} câu, mã đề có {inLevel.Count}.";
            var surplus = 0;
            foreach (var cell in levelCells.Where(c => c.ChapterId != null))
            {
                var n = inLevel.Count(q => q.ChapterId == cell.ChapterId);
                if (n < cell.Count) return $"BLUEPRINT_MISMATCH: ô chương #{cell.ChapterId} / mức độ #{level} cần {cell.Count} câu, mã đề có {n}.";
                surplus += n - cell.Count;
            }
            var specificChapters = levelCells.Where(c => c.ChapterId != null).Select(c => c.ChapterId).ToHashSet();
            surplus += inLevel.Count(q => !specificChapters.Contains(q.ChapterId));
            var anyCount = levelCells.Where(c => c.ChapterId == null).Sum(c => c.Count);
            if (surplus != anyCount) return $"BLUEPRINT_MISMATCH: mức độ #{level} thừa {surplus} câu ngoài các ô có chương (ô \"chương bất kỳ\" cần {anyCount}).";
        }
        return null;
    }

    /// <summary>p ước lượng theo mức độ = p trung bình của câu có dữ liệu cùng mức độ; mức độ chưa có dữ liệu → 0.5.</summary>
    public static IReadOnlyDictionary<int, decimal> LevelMeans(IEnumerable<(int? LevelId, decimal P, bool HasData)> questions) =>
        questions.Where(x => x.HasData && x.LevelId != null).GroupBy(x => x.LevelId!.Value)
            .ToDictionary(g => g.Key, g => Math.Round(g.Average(x => x.P), 3));

    private sealed class Unit
    {
        public required IReadOnlyList<BlueprintCandidate> Items { get; init; }
        public int Size => Items.Count;
        public double P;           // tổng p của các câu
        public double Penalty;     // phạt lộ đề
        public int Key => Items[0].Id;
    }

    public static BlueprintPlan Plan(IReadOnlyList<BlueprintCell> cells, IReadOnlyList<BlueprintCandidate> candidates,
        IReadOnlyDictionary<int, int> groupSizes, BlueprintSettings s)
    {
        var random = new Random(s.Seed);
        var now = s.NowUtc ?? DateTime.UtcNow;
        double PenaltyOf(BlueprintCandidate c)
        {
            // Review N1: luôn ưu tiên câu chưa lộ; AllowExposed chỉ là "chấp nhận câu lộ" (không cảnh báo EXPOSED_USED)
            if (!c.Exposed) return 0;
            // lộ càng gần đây và càng nhiều lượt thì phạt càng nặng (ưu tiên câu lộ lâu nhất, ít lượt nhất)
            var age = c.LastExposedUtc == null ? 0 : Math.Clamp((now - c.LastExposedUtc.Value).TotalDays / Math.Max(1, s.ExposureDays), 0, 1);
            return 1 + (1 - age) + Math.Min(c.ExposureCount, 100) / 1000.0;
        }
        // Thứ tự ô: ô có chương trước (ít ứng viên trước), "chương bất kỳ" sau — để ô hẹp lấy câu trước
        var order = Enumerable.Range(0, cells.Count)
            .OrderBy(i => cells[i].ChapterId == null ? 1 : 0)
            .ThenBy(i => candidates.Count(c => Matches(cells[i], c.ChapterId, c.LevelId))).ToList();
        var pools = new List<Unit>[cells.Count];
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            pools[i] = GroupedSelection.Units(candidates.Where(c => Matches(cell, c.ChapterId, c.LevelId)), c => c.GroupId, c => c.GroupOrder, groupSizes)
                .Select(u => new Unit { Items = u, P = u.Sum(x => (double)x.P), Penalty = u.Sum(PenaltyOf) }).OrderBy(u => u.Key).ToList();
        }

        // Thiếu câu: thử gán cả ma trận nhiều lần (đoạn trước / thứ tự xáo khác) — review R2: một lần xáo thất bại không phải thiếu thật.
        // Lần gán thành công được giữ làm phương án dự phòng cho mọi mã đề, nên bước sinh mã đề không bao giờ ném lỗi.
        var shortages = new List<BlueprintShortage>();
        var baseline = Assign(order, cells, pools, [_ => true], new Random(s.Seed), AssignAttempts, out var failures);
        if (baseline == null)
            shortages.AddRange(failures.Select(x => new BlueprintShortage(cells[x.Cell].ChapterId, cells[x.Cell].QuestionLevelId, x.Available, cells[x.Cell].Count)));
        var targetAll = candidates.Count == 0 ? DefaultP : TargetOf(cells, candidates);
        var target = s.TargetP ?? targetAll;
        if (shortages.Count > 0)
            return new BlueprintPlan([], shortages.OrderBy(x => x.ChapterId ?? int.MaxValue).ThenBy(x => x.QuestionLevelId).ToList(),
                Math.Round(target, 3), 0, [], [], s.Seed);

        var variantCount = Math.Clamp(s.VariantCount, 1, MaxVariants);
        var picks = new List<Unit>[variantCount][];
        var inVariant = new HashSet<int>[variantCount];
        var occurrences = new Dictionary<int, int>();
        for (var v = 0; v < variantCount; v++)
        {
            // Ưu tiên đơn vị chưa lộ và chưa dùng ở mã đề trước; không ghép đủ thì nới dần (theo từng ô)
            Func<Unit, bool>[] tiers = [u => u.Penalty == 0 && u.Items.All(x => !occurrences.ContainsKey(x.Id)), u => u.Penalty == 0, _ => true];
            var assigned = Assign(order, cells, pools, tiers, random, AssignAttempts, out _)
                ?? baseline!.Select(list => list.ToList()).ToArray();
            picks[v] = assigned;
            inVariant[v] = assigned.SelectMany(list => list.SelectMany(u => u.Items.Select(x => x.Id))).ToHashSet();
            foreach (var id in inVariant[v]) occurrences[id] = occurrences.GetValueOrDefault(id) + 1;
        }
        // Review N5: chia pool theo kích thước đơn vị một lần — vòng hoán đổi bốc ngẫu nhiên thay vì lọc lại cả pool mỗi vòng
        var bySize = pools.Select(p => p.GroupBy(u => u.Size).ToDictionary(g => g.Key, g => g.ToList())).ToArray();

        // Hoán đổi cục bộ
        var n = cells.Sum(c => c.Count);
        var sumP = new double[variantCount];
        for (var v = 0; v < variantCount; v++) sumP[v] = picks[v].Sum(list => list.Sum(u => u.P));
        var t = (double)target;
        var iterations = s.Iterations > 0 ? s.Iterations : Math.Min(20000, 400 * variantCount + 50 * n);
        for (var it = 0; it < iterations; it++)
        {
            var v = random.Next(variantCount);
            var i = random.Next(cells.Count);
            var list = picks[v][i];
            if (list.Count == 0) continue;
            var k = random.Next(list.Count);
            var oldUnit = list[k];
            var sameSize = bySize[i][oldUnit.Size];
            if (sameSize.Count < 2) continue;
            var newUnit = sameSize[random.Next(sameSize.Count)];
            if (newUnit == oldUnit || newUnit.Items.Any(x => inVariant[v].Contains(x.Id))) continue;
            var before = Math.Pow(sumP[v] / n - t, 2);
            var after = Math.Pow((sumP[v] - oldUnit.P + newUnit.P) / n - t, 2);
            var overlapDelta = -oldUnit.Items.Sum(x => occurrences[x.Id] - 1) + newUnit.Items.Sum(x => occurrences.GetValueOrDefault(x.Id));
            var delta = WeightP * (after - before) + WeightOverlap * overlapDelta + WeightExposure * (newUnit.Penalty - oldUnit.Penalty);
            if (delta >= -1e-12) continue;
            list[k] = newUnit;
            sumP[v] += newUnit.P - oldUnit.P;
            foreach (var x in oldUnit.Items) { inVariant[v].Remove(x.Id); if (--occurrences[x.Id] == 0) occurrences.Remove(x.Id); }
            foreach (var x in newUnit.Items) { inVariant[v].Add(x.Id); occurrences[x.Id] = occurrences.GetValueOrDefault(x.Id) + 1; }
        }

        var variants = new List<BlueprintVariantPlan>();
        for (var v = 0; v < variantCount; v++)
        {
            var byCell = cells.Select((_, i) => (IReadOnlyList<int>)picks[v][i].OrderBy(u => u.Key).SelectMany(u => u.Items.Select(x => x.Id)).ToList()).ToList();
            var items = picks[v].SelectMany(list => list.SelectMany(u => u.Items)).ToList();
            variants.Add(new BlueprintVariantPlan(byCell.SelectMany(x => x).ToList(), byCell,
                Math.Round(items.Average(x => x.P), 3), Math.Round((decimal)items.Count(x => x.HasData) / items.Count, 3),
                items.Where(x => x.Exposed).Select(x => x.Id).OrderBy(x => x).ToList()));
        }
        var overlaps = new List<BlueprintOverlap>();
        for (var a = 0; a < variantCount; a++)
            for (var b = a + 1; b < variantCount; b++)
            {
                var shared = inVariant[a].Count(inVariant[b].Contains);
                overlaps.Add(new BlueprintOverlap(a, b, shared, Math.Round(100m * shared / n, 1)));
            }
        var spread = variants.Max(x => x.MeanP) - variants.Min(x => x.MeanP);
        var warnings = new List<string>();
        if (spread > MaxPSpread) warnings.Add(WarningPSpread);
        if (!s.AllowExposed && variants.Any(x => x.ExposedIds.Count > 0)) warnings.Add(WarningExposed);
        if (s.MaxOverlapPercent != null && overlaps.Any(x => x.Percent > s.MaxOverlapPercent)) warnings.Add(WarningOverlap);
        return new BlueprintPlan(variants, [], Math.Round(target, 3), spread, overlaps, warnings, s.Seed);
    }

    private const int AssignAttempts = 24;

    /// <summary>
    /// Gán câu cho mọi ô của một mã đề (một câu chỉ thuộc một ô). Mỗi lần thử: lần đầu ưu tiên đoạn (đơn vị lớn) — đoạn khó đặt hơn câu lẻ,
    /// các lần sau xáo ngẫu nhiên; mỗi ô thử lần lượt các tầng lọc, chọn đúng số câu bằng tham lam rồi quy hoạch động (chính xác).
    /// Trả null nếu mọi lần thử đều hỏng; failures = các ô hỏng của lần thử ưu tiên đoạn (lần đó đi hết mọi ô để báo đủ ô thiếu).
    /// </summary>
    private static List<Unit>[]? Assign(List<int> order, IReadOnlyList<BlueprintCell> cells, List<Unit>[] pools, Func<Unit, bool>[] tiers,
        Random random, int attempts, out List<(int Cell, int Available)> failures)
    {
        failures = [];
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var used = new HashSet<int>();
            var result = new List<Unit>[cells.Count];
            var ok = true;
            foreach (var i in order)
            {
                var free = pools[i].Where(u => u.Items.All(x => !used.Contains(x.Id))).ToList();
                List<Unit>? chosen = null;
                foreach (var tier in tiers)
                {
                    chosen = PickUnits(free.Where(tier).ToList(), cells[i].Count, random, largeFirst: attempt == 0);
                    if (chosen != null) break;
                }
                if (chosen == null)
                {
                    ok = false;
                    if (attempt != 0) break;
                    failures.Add((i, free.Sum(u => u.Size)));
                    continue;
                }
                result[i] = chosen;
                foreach (var x in chosen.SelectMany(u => u.Items)) used.Add(x.Id);
            }
            if (ok) return result;
        }
        return null;
    }

    /// <summary>Đúng count câu từ các đơn vị: tham lam theo thứ tự (xáo, hoặc đơn vị lớn trước); không đủ thì quy hoạch động tổng con.</summary>
    private static List<Unit>? PickUnits(List<Unit> units, int count, Random random, bool largeFirst)
    {
        if (count == 0) return [];
        if (units.Sum(u => u.Size) < count) return null;
        var ordered = units.OrderBy(_ => random.Next()).ToList();
        if (largeFirst) ordered = ordered.OrderByDescending(u => u.Size).ToList();
        var greedy = new List<Unit>();
        var remaining = count;
        foreach (var u in ordered)
        {
            if (u.Size > remaining) continue;
            greedy.Add(u); remaining -= u.Size;
            if (remaining == 0) return greedy;
        }
        // Quy hoạch động: from[s] = chỉ số đơn vị đặt tổng s lần đầu (giữ thứ tự ưu tiên), -1 = chưa đạt
        var from = Enumerable.Repeat(-1, count + 1).ToArray();
        var reached = new bool[count + 1]; reached[0] = true;
        for (var k = 0; k < ordered.Count && !reached[count]; k++)
        {
            var size = ordered[k].Size;
            for (var sum = count; sum >= size; sum--)
                if (!reached[sum] && reached[sum - size]) { reached[sum] = true; from[sum] = k; }
        }
        if (!reached[count]) return null;
        var picked = new List<Unit>();
        for (var sum = count; sum > 0; sum -= ordered[from[sum]].Size) picked.Add(ordered[from[sum]]);
        return picked;
    }

    /// <summary>p mục tiêu mặc định: trung bình có trọng số (số câu của ô) của p trung bình các ứng viên khớp ô.</summary>
    public static decimal TargetOf(IReadOnlyList<BlueprintCell> cells, IReadOnlyList<BlueprintCandidate> candidates)
    {
        decimal sum = 0; var total = 0;
        foreach (var cell in cells)
        {
            var matching = candidates.Where(c => Matches(cell, c.ChapterId, c.LevelId)).ToList();
            sum += cell.Count * (matching.Count == 0 ? DefaultP : matching.Average(x => x.P));
            total += cell.Count;
        }
        return total == 0 ? DefaultP : Math.Round(sum / total, 3);
    }
}
