using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Project.Application.Services;

/// <summary>Một dòng nhật ký liêm chính đủ để tổng hợp (không phụ thuộc EF).</summary>
public sealed record IntegrityEventRow(string Kind, string Source, DateTime RecordedAtUtc, string? DetailJson);

/// <summary>Ngưỡng gắn cờ "cần xem" (Q25-8 a) — cấu hình ở appsettings "Integrity".</summary>
public sealed record IntegrityThresholds(int TabSwitches = 3, int HiddenSeconds = 60, int Pastes = 1, int IpChanges = 2);

/// <summary>Cấu hình "Integrity" ở appsettings (kiểm khi khởi động). Ngưỡng 0 = tắt luật đó.</summary>
public sealed class IntegrityOptions
{
    public int FlagTabSwitches { get; set; } = 3;
    public int FlagHiddenSeconds { get; set; } = 60;
    public int FlagPastes { get; set; } = 1;
    /// <summary>Số lần đổi IP (cùng họ địa chỉ, đã giới hạn tần suất) để gắn cờ — mạng di động đổi IP 1 lần là bình thường.</summary>
    public int FlagIpChanges { get; set; } = 2;
    public int MaxClientEvents { get; set; } = 500;

    public IntegrityThresholds Thresholds => new(FlagTabSwitches, FlagHiddenSeconds, FlagPastes, FlagIpChanges);

    public IntegrityOptions Validate()
    {
        if (FlagTabSwitches is < 0 or > 1000 || FlagHiddenSeconds is < 0 or > 86400 || FlagPastes is < 0 or > 1000 || FlagIpChanges is < 0 or > 1000 ||
            MaxClientEvents is < 10 or > 10000)
            throw new InvalidOperationException("Integrity: ngưỡng không hợp lệ.");
        return this;
    }
}

public sealed record IntegritySummary(IReadOnlyDictionary<string, int> Counts, int TabSwitches, int HiddenSeconds, int Pastes,
    int OtherDevices, int IpChanges, int IpBlocked, bool VoidRequested, IReadOnlyList<string> Flags);

/// <summary>Sự kiện trình duyệt đã kiểm và chuẩn hóa.</summary>
public sealed record ClientIntegrityEvent(Guid EventId, string Kind, DateTime? ClientAtUtc, string? DetailJson);

/// <summary>
/// To-be T25: luật nhật ký liêm chính — loại sự kiện, tổng hợp + cờ "cần xem" (minh bạch, kèm lý do; không bao giờ là "gian lận"),
/// dải mạng phòng máy (CIDR), khóa phiên (chỉ lưu hash).
/// </summary>
public static class IntegrityRules
{
    public const byte LevelNormal = 0;
    public const byte LevelLab = 1;
    public const int MaxNetworks = 20;
    public const int MaxBatch = 50;
    public const int DetailMaxLength = 500;
    public const long MaxDurationMs = 3L * 60 * 60 * 1000;   // một lần rời tab tính tối đa 3 giờ
    public const int MaxCopyLength = 10_000_000;

    // Phía trình duyệt (Q25-2 a). "hidden" đi qua API rời tab cũ (đếm như trước) rồi ghi thêm vào nhật ký.
    public static readonly IReadOnlySet<string> ClientKinds = new HashSet<string>(StringComparer.Ordinal)
        { "hidden", "visible", "blur", "focus", "fullscreenExit", "copy", "cut", "paste", "offline", "online" };

    // Phía server
    public static readonly IReadOnlySet<string> ServerKinds = new HashSet<string>(StringComparer.Ordinal)
        { "start", "otherDevice", "rebound", "ipChanged", "ipBlocked", "save", "submitted", "timedOut", "voided", "voidRequested",
          "timeExtended" };   // To-be T26: cộng giờ khi có sự cố

    // Thứ tự cờ cố định (hiển thị, lọc)
    /// <summary>Loại sự kiện có thể đổi cờ (ngoài bộ đếm rời tab ở bảng cũ) — chỉ những loại này mới cần tính lại cờ.</summary>
    public static readonly IReadOnlySet<string> FlagKinds = new HashSet<string>(StringComparer.Ordinal)
        { "visible", "paste", "otherDevice", "ipBlocked", "ipChanged" };
    public static bool AffectsFlags(string kind) => FlagKinds.Contains(kind);

    public static readonly IReadOnlyList<string> FlagOrder = ["tabSwitches", "hiddenTime", "otherDevice", "ipOutside", "ipChanged", "paste"];

    public static bool IsLevel(byte? level) => level is LevelNormal or LevelLab;

    /// <summary>Tổng hợp nhật ký của một lượt. <paramref name="countedTabSwitches"/> = bộ đếm rời tab học viên đang thấy (bảng cũ).</summary>
    public static IntegritySummary Summarize(IEnumerable<IntegrityEventRow> events, int countedTabSwitches, IntegrityThresholds thresholds)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long hiddenMs = 0;
        foreach (var e in events)
        {
            counts[e.Kind] = counts.GetValueOrDefault(e.Kind) + 1;
            if (e.Kind == "visible" && e.Source == "client") hiddenMs += Math.Clamp(ReadLong(e.DetailJson, "durationMs") ?? 0, 0, MaxDurationMs);
        }
        var hiddenSeconds = (int)(hiddenMs / 1000);
        var pastes = counts.GetValueOrDefault("paste");
        var otherDevices = counts.GetValueOrDefault("otherDevice");
        var ipChanges = counts.GetValueOrDefault("ipChanged");
        var ipBlocked = counts.GetValueOrDefault("ipBlocked");
        var flags = new List<string>();
        if (thresholds.TabSwitches > 0 && countedTabSwitches >= thresholds.TabSwitches) flags.Add("tabSwitches");
        if (thresholds.HiddenSeconds > 0 && hiddenSeconds >= thresholds.HiddenSeconds) flags.Add("hiddenTime");
        if (otherDevices > 0) flags.Add("otherDevice");
        if (ipBlocked > 0) flags.Add("ipOutside");
        if (thresholds.IpChanges > 0 && ipChanges >= thresholds.IpChanges) flags.Add("ipChanged");
        if (thresholds.Pastes > 0 && pastes >= thresholds.Pastes) flags.Add("paste");
        return new IntegritySummary(counts, countedTabSwitches, hiddenSeconds, pastes, otherDevices, ipChanges, ipBlocked,
            counts.GetValueOrDefault("voidRequested") > 0, flags);
    }

    /// <summary>Cờ lưu trên ExamAttempts (null = không có cờ) để lọc bằng SQL.</summary>
    public static string? FlagsText(IReadOnlyList<string> flags) => flags.Count == 0 ? null : string.Join(',', flags);

    public static IReadOnlyList<string> ParseFlags(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ===== Sự kiện phía trình duyệt =====

    /// <summary>
    /// Kiểm một sự kiện trình duyệt. null = bỏ qua (loại lạ, EventId rỗng). Thời điểm phía máy ngoài khoảng hợp lý thì bỏ thời điểm
    /// (vẫn giữ sự kiện, server luôn ghi thời điểm nhận). Chi tiết chỉ nhận số: length (copy/cut/paste), durationMs (visible).
    /// </summary>
    public static ClientIntegrityEvent? Normalize(Guid eventId, string? kind, DateTime? clientAt, long? length, long? durationMs,
        DateTime attemptStartUtc, DateTime nowUtc)
    {
        if (eventId == Guid.Empty || kind == null || !ClientKinds.Contains(kind)) return null;
        DateTime? at = clientAt is { } value ? DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc) : null;
        if (at != null && (at < attemptStartUtc.AddHours(-1) || at > nowUtc.AddMinutes(5))) at = null;
        string? detail = null;
        if (kind is "copy" or "cut" or "paste" && length is >= 0)
            detail = JsonSerializer.Serialize(new { length = Math.Min(length.Value, MaxCopyLength) });
        else if (kind == "visible" && durationMs is >= 0)
            detail = JsonSerializer.Serialize(new { durationMs = Math.Min(durationMs.Value, MaxDurationMs) });
        return new ClientIntegrityEvent(eventId, kind, at, detail);
    }

    // Review T26 #3: không đổi chữ Việt thành mã thoát Unicode (6 ký tự/chữ) — chi tiết chỉ lưu DB và hiển thị dạng văn bản
    private static readonly JsonSerializerOptions DetailJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Chi tiết sự kiện server: luôn là JSON hợp lệ ≤ 500 ký tự. Quá dài → rút ngắn chuỗi dài nhất (vd. lý do) kèm "…";
    /// không rút được → {"truncated":true}.
    /// </summary>
    public static string? Detail(object? value)
    {
        if (value == null) return null;
        var node = JsonSerializer.SerializeToNode(value, DetailJson);
        var json = node?.ToJsonString(DetailJson) ?? "null";
        if (json.Length <= DetailMaxLength) return json;
        if (node is JsonObject obj)
        {
            var longest = obj.Where(p => p.Value is JsonValue v && v.TryGetValue<string>(out _))
                .Select(p => (p.Key, Text: p.Value!.GetValue<string>())).OrderByDescending(p => p.Text.Length).FirstOrDefault();
            if (longest.Key != null)
            {
                var keep = Math.Max(0, longest.Text.Length - (json.Length - DetailMaxLength) - 1);
                while (true)
                {
                    obj[longest.Key] = longest.Text[..keep] + "…";
                    json = obj.ToJsonString(DetailJson);
                    if (json.Length <= DetailMaxLength) return json;
                    if (keep == 0) break;
                    keep = Math.Max(0, keep - Math.Max(1, json.Length - DetailMaxLength));
                }
            }
        }
        return "{\"truncated\":true}";
    }

    private static long? ReadLong(string? json, string name)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) &&
                v.TryGetInt64(out var n) ? n : null;
        }
        catch (JsonException) { return null; }
    }

    // ===== Dải mạng phòng máy (Q25-5 a) =====

    /// <summary>
    /// Đọc danh sách dải mạng (CIDR IPv4/IPv6 hoặc một địa chỉ), cách nhau dấu phẩy/khoảng trắng/xuống dòng; tối đa 20.
    /// Trả chuỗi chuẩn hóa ("10.0.0.0/24, 2001:db8::/32") hoặc null khi rỗng; lỗi → <paramref name="error"/>.
    /// </summary>
    public static bool TryNormalizeNetworks(string? text, out string? normalized, out string? error)
    {
        normalized = null; error = null;
        var parts = (text ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > MaxNetworks) { error = $"Tối đa {MaxNetworks} dải mạng."; return false; }
        var list = new List<string>();
        foreach (var part in parts)
        {
            if (!TryParseNetwork(part, out var address, out var prefix)) { error = $"Dải mạng không hợp lệ: {part}"; return false; }
            var text2 = $"{Masked(address, prefix)}/{prefix}";
            if (!list.Contains(text2)) list.Add(text2);
        }
        normalized = list.Count == 0 ? null : string.Join(", ", list);
        return true;
    }

    /// <summary>IP có thuộc một trong các dải không. Danh sách rỗng = không giới hạn; IP không đọc được = không thuộc.</summary>
    public static bool IsAllowed(string? ip, string? networks)
    {
        if (string.IsNullOrWhiteSpace(networks)) return true;
        if (ip == null || !IPAddress.TryParse(ip, out var address)) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        foreach (var part in networks.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            if (TryParseNetwork(part, out var net, out var prefix) && net.AddressFamily == address.AddressFamily &&
                Masked(address, prefix).Equals(Masked(net, prefix))) return true;
        return false;
    }

    /// <summary>Hai IP cùng họ (IPv4/IPv6, đã gỡ IPv4-mapped). Mạng dual-stack đổi qua lại v4↔v6 không phải "đổi mạng".</summary>
    public static bool SameFamily(string? a, string? b)
    {
        if (a == null || b == null || !IPAddress.TryParse(a, out var x) || !IPAddress.TryParse(b, out var y)) return false;
        if (x.IsIPv4MappedToIPv6) x = x.MapToIPv4();
        if (y.IsIPv4MappedToIPv6) y = y.MapToIPv4();
        return x.AddressFamily == y.AddressFamily;
    }

    private static bool TryParseNetwork(string text, out IPAddress address, out int prefix)
    {
        address = IPAddress.None; prefix = 0;
        var slash = text.IndexOf('/');
        var host = slash < 0 ? text : text[..slash];
        if (!IPAddress.TryParse(host, out var parsed) || (parsed.AddressFamily != AddressFamily.InterNetwork &&
            parsed.AddressFamily != AddressFamily.InterNetworkV6)) return false;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        var max = parsed.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (slash < 0) prefix = max;
        else if (!int.TryParse(text[(slash + 1)..], out prefix) || prefix < 0 || prefix > max) return false;
        // Chặn dải quá rộng vô nghĩa (0.0.0.0/0 ≈ không giới hạn — khi đó để trống)
        if (prefix == 0) return false;
        address = parsed;
        return true;
    }

    private static IPAddress Masked(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(bytes);
    }

    // ===== Khóa phiên (Q25-4 a) =====

    public static string NewSessionKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashSessionKey(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    public static bool SessionMatches(string? storedHash, string? key)
    {
        if (string.IsNullOrEmpty(storedHash) || string.IsNullOrEmpty(key) || key.Length > 200) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(HashSessionKey(key)));
    }
}
