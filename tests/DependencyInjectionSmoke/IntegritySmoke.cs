using Project.Application.Services;

/// <summary>
/// T25: luật nhật ký liêm chính — tổng hợp + cờ "cần xem", kiểm sự kiện trình duyệt, dải mạng (CIDR), khóa phiên. Không SQL/API.
/// </summary>
internal static class IntegritySmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("INTEGRITY: " + message); }

    public static void Run()
    {
        var t0 = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        var th = new IntegrityThresholds(3, 60, 1);
        IntegrityEventRow E(string kind, string source = "client", string? detail = null) => new(kind, source, t0, detail);

        // ---- Tổng hợp + cờ
        var clean = IntegrityRules.Summarize([E("start", "server"), E("hidden"), E("visible", detail: "{\"durationMs\":5000}")], 1, th);
        Check(clean.Flags.Count == 0 && clean.HiddenSeconds == 5 && clean.Counts["hidden"] == 1, "Clean attempt: no flags, 5s hidden.");
        Check(IntegrityRules.FlagsText(clean.Flags) == null, "No flags → null text.");

        var bad = IntegrityRules.Summarize([
            E("visible", detail: "{\"durationMs\":40000}"), E("visible", detail: "{\"durationMs\":25000}"),
            E("visible", "server", "{\"durationMs\":999999}"),          // server-side visible không tính
            E("visible", detail: "{\"durationMs\":-5}"), E("visible", detail: "rác"),
            E("paste", detail: "{\"length\":12}"), E("otherDevice", "server"), E("ipBlocked", "server"), E("ipChanged", "server"), E("ipChanged", "server"),
            E("voidRequested", "server")], 3, th);
        Check(bad.HiddenSeconds == 65, $"Hidden 40s + 25s = 65 (negative/invalid ignored), got {bad.HiddenSeconds}.");
        Check(bad.Flags.SequenceEqual(IntegrityRules.FlagOrder), $"All six flags in fixed order, got {string.Join(',', bad.Flags)}.");
        Check(bad.VoidRequested && bad.Pastes == 1 && bad.OtherDevices == 1, "Void requested, paste, other device counted.");
        Check(IntegrityRules.ParseFlags(IntegrityRules.FlagsText(bad.Flags)).SequenceEqual(bad.Flags), "Flags text round-trips.");
        var huge = IntegrityRules.Summarize([E("visible", detail: "{\"durationMs\":99999999999}")], 0, th);
        Check(huge.HiddenSeconds == 3 * 60 * 60, "One absence counted at most 3 hours.");
        var oneIp = IntegrityRules.Summarize([E("ipChanged", "server")], 0, th);
        Check(oneIp.IpChanges == 1 && oneIp.Flags.Count == 0, "One IP change (mobile network) is not flagged; default needs 2.");
        Check(IntegrityRules.AffectsFlags("paste") && IntegrityRules.AffectsFlags("ipChanged") && !IntegrityRules.AffectsFlags("blur") &&
              !IntegrityRules.AffectsFlags("save") && !IntegrityRules.AffectsFlags("hidden"), "Only flag kinds trigger a recompute.");
        Check(IntegrityRules.SameFamily("10.0.0.1", "::ffff:10.0.0.9") && IntegrityRules.SameFamily("::1", "2001:db8::1") &&
              !IntegrityRules.SameFamily("10.0.0.1", "2001:db8::1") && !IntegrityRules.SameFamily(null, "10.0.0.1"), "Dual-stack v4↔v6 is not an IP change.");
        var off = IntegrityRules.Summarize([E("paste"), E("ipChanged", "server"), E("ipChanged", "server")], 10, new IntegrityThresholds(0, 0, 0, 0));
        Check(off.Flags.Count == 0, "Threshold 0 turns a rule off.");

        // ---- Sự kiện trình duyệt
        var id = Guid.NewGuid();
        Check(IntegrityRules.Normalize(id, "keylogger", t0, null, null, t0, t0) == null, "Unknown kind rejected.");
        Check(IntegrityRules.Normalize(Guid.Empty, "blur", t0, null, null, t0, t0) == null, "Empty EventId rejected.");
        Check(IntegrityRules.Normalize(id, "start", t0, null, null, t0, t0) == null, "Server kinds cannot come from the browser.");
        var p = IntegrityRules.Normalize(id, "paste", t0.AddMinutes(1), 42, 7, t0, t0.AddMinutes(2))!;
        Check(p.DetailJson == "{\"length\":42}" && p.ClientAtUtc == t0.AddMinutes(1), "Paste keeps only length + client time.");
        var v = IntegrityRules.Normalize(id, "visible", t0.AddDays(2), null, 3000, t0, t0.AddMinutes(2))!;
        Check(v.DetailJson == "{\"durationMs\":3000}" && v.ClientAtUtc == null, "Implausible client time dropped, event kept.");
        Check(IntegrityRules.Normalize(id, "blur", null, 5, 5, t0, t0)!.DetailJson == null, "Blur has no detail.");

        // ---- Dải mạng
        Check(IntegrityRules.TryNormalizeNetworks(" 10.0.0.7/24,192.168.1.5\n2001:db8::1/32 10.0.0.0/24", out var nets, out _) &&
              nets == "10.0.0.0/24, 192.168.1.5/32, 2001:db8::/32", $"Normalize + dedupe, got {nets}.");
        Check(IntegrityRules.TryNormalizeNetworks("", out var none, out _) && none == null, "Empty → null (no restriction).");
        Check(!IntegrityRules.TryNormalizeNetworks("10.0.0.0/33", out _, out var err) && err!.Contains("10.0.0.0/33"), "Bad prefix rejected.");
        Check(!IntegrityRules.TryNormalizeNetworks("0.0.0.0/0", out _, out _), "/0 rejected.");
        Check(!IntegrityRules.TryNormalizeNetworks("abc", out _, out _), "Garbage rejected.");
        Check(!IntegrityRules.TryNormalizeNetworks(string.Join(',', Enumerable.Range(1, 21).Select(i => $"10.0.{i}.0/24")), out _, out _),
            "More than 20 rejected.");
        Check(IntegrityRules.IsAllowed("10.0.0.200", nets) && IntegrityRules.IsAllowed("::ffff:10.0.0.9", nets) &&
              IntegrityRules.IsAllowed("2001:db8:5::9", nets) && IntegrityRules.IsAllowed("192.168.1.5", nets), "Inside ranges allowed.");
        Check(!IntegrityRules.IsAllowed("10.0.1.1", nets) && !IntegrityRules.IsAllowed("192.168.1.6", nets) &&
              !IntegrityRules.IsAllowed(null, nets) && !IntegrityRules.IsAllowed("x", nets), "Outside / unknown IP blocked.");
        Check(IntegrityRules.IsAllowed(null, null) && IntegrityRules.IsAllowed("1.2.3.4", " "), "No ranges → no restriction.");

        // ---- Khóa phiên
        var key = IntegrityRules.NewSessionKey();
        var hash = IntegrityRules.HashSessionKey(key);
        Check(key.Length >= 40 && hash.Length == 64 && hash == hash.ToLowerInvariant(), "Key + SHA-256 hex hash.");
        Check(IntegrityRules.SessionMatches(hash, key) && !IntegrityRules.SessionMatches(hash, key + "x") &&
              !IntegrityRules.SessionMatches(hash, null) && !IntegrityRules.SessionMatches(null, key), "Session match.");
        Check(IntegrityRules.NewSessionKey() != key, "Keys are random.");
        Check(IntegrityRules.IsLevel(0) && IntegrityRules.IsLevel(1) && !IntegrityRules.IsLevel(2) && !IntegrityRules.IsLevel(null), "Levels 0/1.");
        Check(IntegrityRules.Detail(new { text = new string('x', 900) })!.Length <= 500, "Detail capped at 500.");
        // Review T26 #3: chữ Việt giữ nguyên; lý do dài bị rút ngắn nhưng JSON vẫn đọc được, giữ số phút
        var longReason = IntegrityRules.Detail(new { minutes = 10, reason = string.Concat(Enumerable.Repeat("Mất điện phòng thi ", 40)), total = 25 })!;
        using (var doc = System.Text.Json.JsonDocument.Parse(longReason))
            Check(longReason.Length <= 500 && doc.RootElement.GetProperty("minutes").GetInt32() == 10 && doc.RootElement.GetProperty("total").GetInt32() == 25
                  && doc.RootElement.GetProperty("reason").GetString()!.EndsWith("…"), "Long reason trimmed, JSON valid.");
        Check(IntegrityRules.Detail(new { reason = "Mất điện" }) == "{\"reason\":\"Mất điện\"}", "Vietnamese kept unescaped.");
        Console.WriteLine("INTEGRITY_FLAGS_CIDR_SESSION_KEY=PASS (isolated; no SQL/API)");
    }
}
