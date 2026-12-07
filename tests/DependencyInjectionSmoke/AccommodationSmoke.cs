using Project.Application.Services;

/// <summary>
/// T26: hạn nộp có gia hạn (biên giờ đóng lịch, các mức %), cộng giờ khi có sự cố, mô tả ảnh. Hàm thuần — không SQL/API.
/// </summary>
internal static class AccommodationSmoke
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("ACCOMMODATION: " + message); }

    public static void Run()
    {
        var t0 = new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc);
        var end = t0.AddMinutes(90);

        // ---- Mức gia hạn
        Check(AttemptTiming.ExtraTimeLevels.SequenceEqual([0, 25, 50, 100]), "Levels 0/25/50/100.");
        Check(!AttemptTiming.IsValidExtraPercent(30) && !AttemptTiming.IsValidExtraPercent(-25) && AttemptTiming.IsValidExtraPercent(50), "Only preset levels valid.");
        Check(AttemptTiming.ExtraMinutes(60, 25) == 15 && AttemptTiming.ExtraMinutes(45, 25) == 12 && AttemptTiming.ExtraMinutes(45, 50) == 23 &&
              AttemptTiming.ExtraMinutes(45, 100) == 45 && AttemptTiming.ExtraMinutes(45, 0) == 0, "Extra minutes = ceil(duration × %).");
        Throws(() => AttemptTiming.ExtraMinutes(60, 30), "Invalid percent throws.");
        Throws(() => AttemptTiming.ExtraMinutes(0, 50), "Zero duration throws.");

        // ---- Hạn nộp (Q26-3 a)
        Check(AttemptTiming.Deadline(t0, 60, end) == t0.AddMinutes(60), "No accommodation, early start: start + duration.");
        Check(AttemptTiming.Deadline(t0.AddMinutes(60), 60, end) == end, "No accommodation, late start: capped at schedule end (unchanged).");
        Check(AttemptTiming.Deadline(t0, 60, end, 50) == t0.AddMinutes(90), "+50 %, early start: start + 90.");
        Check(AttemptTiming.Deadline(t0.AddMinutes(60), 60, end, 50) == end.AddMinutes(30),
            "+50 %, late start: may pass schedule end by exactly the extra 30 minutes.");
        Check(AttemptTiming.Deadline(t0.AddMinutes(10), 60, end, 100) == t0.AddMinutes(130), "+100 %, start at +10: min(+130, end+60=+150) = +130.");
        Check(AttemptTiming.Deadline(t0.AddMinutes(89), 60, end, 25) == end.AddMinutes(15), "Last-minute start keeps only the extra part.");

        // ---- Cộng giờ (Q26-5 a)
        var d = t0.AddMinutes(60);
        Check(AttemptTiming.Extend(d, 0, 10) == d.AddMinutes(10), "Extend by 10 minutes.");
        Check(AttemptTiming.Extend(d, 0, 0) == null && AttemptTiming.Extend(d, 0, 61) == null && AttemptTiming.Extend(d, 0, -5) == null, "1–60 per grant.");
        Check(AttemptTiming.Extend(d, 60, 60) == d.AddMinutes(60) && AttemptTiming.Extend(d, 61, 60) == null &&
              AttemptTiming.Extend(d, 120, 1) == null, "Total granted ≤ 120 minutes.");

        // ---- Mô tả ảnh (Q26-9 a)
        Check(MediaAltText.Validate("image", "  ", true, out var a1) == "MEDIA_ALT_REQUIRED" && a1 == null, "Image needs alt text.");
        Check(MediaAltText.Validate("audio", null, true, out var a2) == null && a2 == null, "Audio alt optional.");
        Check(MediaAltText.Validate("image", "  Biểu đồ cột  ", true, out var a3) == null && a3 == "Biểu đồ cột", "Alt text trimmed.");
        Check(MediaAltText.Validate("image", new string('x', 251), true, out _) == "MEDIA_ALT_TOO_LONG", "Alt text ≤ 250.");
        Check(MediaAltText.IsMissing("image", null) && MediaAltText.IsMissing("image", " ") && !MediaAltText.IsMissing("audio", null) &&
              !MediaAltText.IsMissing("image", "x"), "Missing-alt label only for images.");

        // ---- Sự kiện liêm chính mới
        Check(IntegrityRules.ServerKinds.Contains("timeExtended") && !IntegrityRules.AffectsFlags("timeExtended"), "timeExtended is a server kind, no flag.");
        Console.WriteLine("ACCOMMODATION_DEADLINE_EXTEND_ALT=PASS (isolated; no SQL/API)");
    }

    private static void Throws(Action action, string message)
    {
        try { action(); } catch (ArgumentOutOfRangeException) { return; }
        throw new Exception("ACCOMMODATION: " + message);
    }
}
