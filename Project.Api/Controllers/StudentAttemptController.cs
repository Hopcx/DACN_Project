using System.Data;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Application.Common;
using Project.Application.DTOs.AttemptDTO;
using Project.Application.Services;
using Project.Domain.Entities;
using Project.Domain.ValueObjects;
using Project.Infrastructure.Persistence;
using Project.Api.Services;

namespace Project.Api.Controllers;

[ApiController]
[Authorize(Policy = "Student")]
[Route("web/attempts")]
public class StudentAttemptController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    private readonly ScheduleWriteGuard _guard;
    private readonly AttemptFinalizer _finalizer;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly MediaSettings _media;
    private readonly IntegrityOptions _integrity;
    public StudentAttemptController(ProjectDACNDbContext db, ScheduleWriteGuard guard, AttemptFinalizer finalizer, MediaSettings media,
        IntegrityOptions integrity)
    { _db = db; _guard = guard; _finalizer = finalizer; _media = media; _integrity = integrity; }

    // ===== To-be T25: khóa phiên + mạng phòng máy + nhật ký liêm chính =====
    public const string SessionHeader = "X-Attempt-Session";
    /// <summary>FE hiện tại luôn gửi header; "none" = thiết bị/trình duyệt chưa có khóa (khác với client cũ không gửi header).</summary>
    public const string NoSessionKey = "none";
    // Giới hạn tần suất theo học viên cho 2 endpoint sự kiện (mỗi lần gọi lấy khóa ghi toàn cục) — review T25 #1
    private static readonly PartitionedRateLimiter<string> EventLimiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions {
            PermitLimit = key.StartsWith("v:", StringComparison.Ordinal) ? 60 : 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    private static bool Allow(string kind, Guid userId)
    {
        using var lease = EventLimiter.AttemptAcquire($"{kind}:{userId}");
        return lease.IsAcquired;
    }
    private static IActionResult TooMany() => new ObjectResult(ApiResponse<string>.Fail("TOO_MANY_REQUESTS")) { StatusCode = 429 };
    private static readonly TimeSpan Throttle = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LateEventWindow = TimeSpan.FromMinutes(5);
    private sealed record Security(byte Level, string? Networks);

    private async Task<Security> SecurityOf(int scheduleId) => await _db.ExamSchedules.AsNoTracking().Where(x => x.Id == scheduleId)
        .Select(x => new Security(x.SecurityLevel, x.Room != null ? x.Room.AllowedNetworks : null)).FirstAsync();

    private string? SessionKey() => Request.Headers.TryGetValue(SessionHeader, out var value) && value.Count > 0 ? value[0] : null;
    private string? ClientIp() => IntegrityLog.RemoteIp(HttpContext);

    /// <summary>
    /// Kiểm thiết bị của một lượt đang làm. Mức 1 (phòng máy): ngoài dải mạng → 403 IP_NOT_ALLOWED; khóa phiên sai/thiếu → 409
    /// ATTEMPT_SESSION_LOCKED. Mức 0: chỉ ghi nhận (otherDevice khi gửi khóa khác). <paramref name="mayIssue"/> (Start mở lại, GET):
    /// lượt chưa có khóa (sau "cho làm tiếp trên thiết bị mới") hoặc mức 0 đổi thiết bị → cấp khóa mới.
    /// </summary>
    private async Task<(IActionResult? Deny, string? NewKey)> CheckDevice(ExamAttempt row, Security security, DateTime now, bool mayIssue)
    {
        var ip = ClientIp();
        var lab = security.Level == IntegrityRules.LevelLab;
        if (lab && !IntegrityRules.IsAllowed(ip, security.Networks))
        {
            await IntegrityLog.AddThrottledAsync(_db, row.Id, "ipBlocked", ip, null, now, Throttle);
            return (StatusCode(403, ApiResponse<string>.Fail("IP_NOT_ALLOWED")), null);
        }
        if (ip != null && row.LastIp != ip)
        {
            // Dual-stack (v4↔v6) không tính; cùng họ thì ghi tối đa 1 lần/phút (mạng di động) — cờ cần ≥ FlagIpChanges lần (review T25 #2)
            if (row.LastIp != null && IntegrityRules.SameFamily(row.LastIp, ip))
                await IntegrityLog.AddThrottledAsync(_db, row.Id, "ipChanged", ip, new { from = row.LastIp }, now, Throttle);
            row.LastIp = ip;
        }
        var key = SessionKey();
        if (row.SessionKeyHash == null)
        {
            if (!mayIssue) return lab ? (Deny("ATTEMPT_SESSION_LOCKED"), null) : (null, null);
            var issued = IntegrityRules.NewSessionKey();
            row.SessionKeyHash = IntegrityRules.HashSessionKey(issued);
            IntegrityLog.Add(_db, row.Id, "start", ip, new { resumed = true }, null, now);
            return (null, issued);
        }
        if (IntegrityRules.SessionMatches(row.SessionKeyHash, key)) return (null, null);
        if (lab)
        {
            await IntegrityLog.AddThrottledAsync(_db, row.Id, "otherDevice", ip, new { locked = true }, now, Throttle);
            return (Deny("ATTEMPT_SESSION_LOCKED"), null);
        }
        // Mức 0: client cũ không gửi header → không suy diễn là thiết bị khác; FE hiện tại gửi "none" khi chưa có khóa (review T25 #3)
        if (string.IsNullOrEmpty(key)) return (null, null);
        await IntegrityLog.AddThrottledAsync(_db, row.Id, "otherDevice", ip, new { locked = false }, now, Throttle);
        if (!mayIssue) return (null, null);
        var replaced = IntegrityRules.NewSessionKey();
        row.SessionKeyHash = IntegrityRules.HashSessionKey(replaced);
        IntegrityLog.Add(_db, row.Id, "start", ip, new { resumed = true }, null, now);
        return (null, replaced);
    }

    private async Task Persist(ExamAttempt row)
    {
        if (_db.ChangeTracker.Entries<AttemptIntegrityEvent>().Any(x => x.State == EntityState.Added && x.Entity.AttemptId == row.Id &&
                IntegrityRules.AffectsFlags(x.Entity.Kind)))
            await IntegrityLog.RefreshFlagsAsync(_db, row, _integrity.Thresholds);
        await _db.SaveChangesAsync();
    }

    private Guid? Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static IActionResult Deny(string code) => new ConflictObjectResult(ApiResponse<string>.Fail(code));
    private static AttemptSnapshot Snapshot(ExamAttempt row) => JsonSerializer.Deserialize<AttemptSnapshot>(row.SnapshotJson, Json)!;
    private static IReadOnlyList<AttemptAnswerDto> Draft(ExamAttempt row) =>
        JsonSerializer.Deserialize<List<AttemptAnswerDto>>(row.DraftJson, Json)!;
    // T21: ân hạn khi kẹp thời gian làm câu (độ trễ mạng giữa đồng hồ client và lúc server nhận)
    private static readonly TimeSpan TimingGrace = TimeSpan.FromSeconds(5);

    private object PublicState(ExamAttempt row, DateTime now, string? sessionKey = null, byte? securityLevel = null)
    {
        var finished = row.State != "inProgress";
        var result = row.Submission;
        var voided = result?.VoidedAtUtc != null;
        return new {
            attemptId = row.Id, scheduleId = row.ExamScheduleId, state = voided ? "voided" : row.State,
            // To-be T25: khóa phiên chỉ trả đúng lúc cấp (server chỉ lưu hash); mức bảo mật của lịch
            sessionKey, securityLevel,
            examName = Snapshot(row).ExamName,
            serverNow = now, deadline = Utc(row.DeadlineUtc), revision = row.Revision,
            // To-be T26: mức gia hạn đã chụp + tổng phút được cộng khi có sự cố
            extraTimePercent = row.ExtraTimePercent, extraMinutesGranted = row.ExtraMinutesGranted,
            // To-be T15: media kèm URL ký cho chính học viên, chỉ khi còn đang làm (QT15-2)
            questions = finished ? Array.Empty<AttemptQuestionDto>() : AttemptSnapshotFactory.ForStudent(Snapshot(row), MediaUrlFactory.For(_media, row.UserId)),
            // To-be T18: đoạn dùng chung, cùng điều kiện với câu hỏi (chỉ khi còn đang làm)
            groups = finished ? Array.Empty<AttemptGroupDto>() : AttemptSnapshotFactory.GroupsForStudent(Snapshot(row), MediaUrlFactory.For(_media, row.UserId)),
            savedAnswers = finished ? Array.Empty<AttemptAnswerDto>() : Draft(row),
            result = finished && !voided && row.AllowViewResult && result != null
                ? new { totalMark = result.TotalMark, isPassed = result.IsPassed,
                    submittedAt = Utc(result.SubmittedAtUtc), timeTakenSeconds = result.TimeTakenSeconds }
                : null
        };
    }

    private async Task<ExamAttempt?> Owned(Guid id, Guid userId) =>
        await _db.ExamAttempts.Include(x => x.Submission).FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId &&
            _db.ClassExamSchedules.Any(link => link.ExamScheduleId == x.ExamScheduleId &&
                link.Class.Status == 1 && link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)));

    // All attempt mutations and timeout finalization use the same transaction-scoped SQL lock.
    private async Task FinishIfExpired(ExamAttempt row, DateTime now)
    {
        if (row.State == "inProgress" && AttemptTiming.IsExpired(now, row.DeadlineUtc))
            await _finalizer.FinalizeAsync(row, now, true);
    }

    // New DACN attempts only. Legacy DoingExam/Submission have no trustworthy snapshot
    // linkage and are deliberately excluded until Task12 reconciliation.
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] string? state = null)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        if (page < 1 || page > 100000 || pageSize is < 1 or > 100 ||
            (state != null && state is not ("inProgress" or "submitted" or "timedOut" or "voided")))
            return BadRequest(ApiResponse<string>.Fail("INVALID_PAGING"));
        var query = _db.ExamAttempts.AsNoTracking().Where(x => x.UserId == userId.Value);
        if (state == "voided") query = query.Where(x => x.Submission != null && x.Submission.VoidedAtUtc != null);
        else if (state != null) query = query.Where(x => x.State == state &&
            (x.Submission == null || x.Submission.VoidedAtUtc == null));
        var totalCount = await query.CountAsync();
        var now = DateTime.UtcNow;
        var rows = await (from attempt in query
            join schedule in _db.ExamSchedules.AsNoTracking() on attempt.ExamScheduleId equals schedule.Id
            join exam in _db.Exams.AsNoTracking() on attempt.ExamId equals exam.Id
            orderby attempt.StartedAtUtc descending, attempt.Id descending
            select new {
                attempt.Id, attempt.ExamScheduleId, attempt.ExamId,
                ExamName = exam.Name, ScheduleTitle = schedule.Title,
                exam.NumberOfRepeat, ScheduleEndUtc = schedule.EndTime, ScheduleIsUtc = schedule.IsTimeUtc,
                // To-be T26 (Q26-3 a): còn lượt được gia hạn đang làm quá giờ đóng lịch → chưa mở xem lại
                LiveExtended = _db.ExamAttempts.Any(other => other.ExamScheduleId == attempt.ExamScheduleId &&
                    other.State == "inProgress" && other.DeadlineUtc > now),
                // Thứ tự lượt trong cùng lịch (1-based), cùng cách đếm NumberOfRepeat khi Start.
                AttemptNumber = _db.ExamAttempts.Count(other => other.UserId == attempt.UserId &&
                    other.ExamScheduleId == attempt.ExamScheduleId && other.StartedAtUtc <= attempt.StartedAtUtc),
                attempt.StartedAtUtc, attempt.DeadlineUtc, attempt.FinishedAtUtc,
                attempt.State, attempt.AllowViewResult,
                SubmittedAtUtc = attempt.Submission == null ? (DateTime?)null : attempt.Submission.SubmittedAtUtc,
                TotalMark = attempt.Submission == null ? (decimal?)null : attempt.Submission.TotalMark,
                IsPassed = attempt.Submission == null ? (bool?)null : attempt.Submission.IsPassed,
                TimeTakenSeconds = attempt.Submission == null ? (long?)null : attempt.Submission.TimeTakenSeconds,
                VoidedAtUtc = attempt.Submission == null ? (DateTime?)null : attempt.Submission.VoidedAtUtc
            }).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var items = rows.Select(x => new {
            attemptId = x.Id, scheduleId = x.ExamScheduleId, examId = x.ExamId,
            examName = x.ExamName, scheduleTitle = x.ScheduleTitle,
            attemptNumber = x.AttemptNumber, numberOfRepeat = x.NumberOfRepeat,
            // Cùng điều kiện với GET review: đã chốt, chưa hủy, được xem kết quả, lịch UTC đã kết thúc.
            reviewAvailable = !x.VoidedAtUtc.HasValue && x.AllowViewResult && x.TotalMark.HasValue &&
                x.State != "inProgress" && x.ScheduleIsUtc && now >= Utc(x.ScheduleEndUtc) && !x.LiveExtended,
            state = x.VoidedAtUtc.HasValue ? "voided" : x.State,
            pendingFinalization = x.State == "inProgress" && AttemptTiming.IsExpired(now, x.DeadlineUtc),
            startedAt = Utc(x.StartedAtUtc), deadline = Utc(x.DeadlineUtc),
            finishedAt = x.FinishedAtUtc.HasValue ? Utc(x.FinishedAtUtc.Value) : (DateTime?)null,
            submittedAt = x.SubmittedAtUtc.HasValue ? Utc(x.SubmittedAtUtc.Value) : (DateTime?)null,
            result = !x.VoidedAtUtc.HasValue && x.AllowViewResult && x.TotalMark.HasValue && x.IsPassed.HasValue
                ? new { totalMark = x.TotalMark.Value, isPassed = x.IsPassed.Value,
                    timeTakenSeconds = x.TimeTakenSeconds }
                : null
        }).ToList();
        return Ok(ApiResponse<object>.Ok(new { scope = "dacnAttemptsOnly", page, pageSize, totalCount, state, items }));
    }

    [HttpGet("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        if (row.Submission?.VoidedAtUtc != null) return StatusCode(403, ApiResponse<string>.Fail("ATTEMPT_VOIDED"));
        if (row.State == "inProgress" || row.Submission == null)
            return Conflict(ApiResponse<string>.Fail("ATTEMPT_NOT_FINALIZED"));
        if (!row.AllowViewResult) return StatusCode(403, ApiResponse<string>.Fail("RESULT_NOT_RELEASED"));
        var schedule = await _db.ExamSchedules.AsNoTracking().FirstAsync(x => x.Id == row.ExamScheduleId);
        var reviewNow = DateTime.UtcNow;
        // To-be T26 (Q26-3 a): học viên được gia hạn có thể còn làm sau giờ đóng lịch — chờ tới khi không còn lượt nào đang làm
        if (!schedule.IsTimeUtc || reviewNow < Utc(schedule.EndTime) || await AttemptAccommodation.LiveAfterAsync(_db, schedule.Id, reviewNow))
            return StatusCode(403, ApiResponse<string>.Fail("REVIEW_NOT_RELEASED"));
        var snapshot = Snapshot(row);
        var answers = JsonSerializer.Deserialize<List<AttemptAnswerDto>>(row.Submission.AnswersJson, Json)
            ?? new List<AttemptAnswerDto>();
        var byQuestion = answers.ToDictionary(x => x.QuestionId);
        var partial = ScoringPolicies.IsPartial(snapshot);   // To-be T21
        // To-be T24 (Q24-5 a): hiểu sai của phương án sai đã chọn — chỉ ở đây (đã đủ điều kiện xem đáp án)
        var hints = await MisconceptionHints.ForAnswersAsync(_db, snapshot.Questions.SelectMany(q =>
            MisconceptionHints.SelectedWrong(q, byQuestion.GetValueOrDefault(q.Id)?.SelectedAnswerIds ?? [])));
        var questions = snapshot.Questions.Select(question =>
        {
            var answer = byQuestion.GetValueOrDefault(question.Id) ?? new AttemptAnswerDto(question.Id, Array.Empty<Guid>());
            var shortAnswer = AnswerGrading.IsShortAnswer(question);
            var selected = answer.SelectedAnswerIds.ToHashSet();
            return new {
            id = question.Id, questionTypeId = question.QuestionTypeId, content = question.Content,
            groupId = question.GroupId,   // To-be T18
            selectedAnswerIds = answer.SelectedAnswerIds,
            // To-be T16: câu điền ngắn không có lựa chọn — trả bài làm + đáp án chấp nhận; mọi câu có isCorrect (cùng hàm với điểm)
            options = question.Options.Where(_ => !shortAnswer).Select(option => new {
                id = option.Id, content = option.Content, isCorrect = option.IsCorrect,
                matchId = option.MatchId, matchContent = option.MatchContent,   // T17: cặp đúng (loại 5), chỉ khi được xem lại
                misconception = MisconceptionHints.For(question, option, selected, hints),   // To-be T24
                explanation = OptionExplanations.Visible(question, option, selected)   // To-be T27 (Q27-6 a)
            }).ToList(),
            text = shortAnswer ? answer.Text : null,
            acceptedAnswers = shortAnswer ? AnswerGrading.AcceptedAnswers(question) : null,
            // To-be T17: câu trả lời từng mục, đáp án đúng từng mục, vế phải theo thứ tự học viên đã thấy
            items = AnswerGrading.HasItems(question) ? answer.Items ?? [] : null,
            correctItems = AnswerGrading.CorrectItems(question),
            matches = AttemptSnapshotFactory.MatchesFor(question),
            isCorrect = AnswerGrading.IsCorrect(question, answer),
            // To-be T21: chấm theo cách chấm chụp trong snapshot — tỉ lệ, điểm đạt được / điểm câu, thời gian làm câu
            scoreFraction = AnswerGrading.ScoreFraction(question, answer, partial), point = question.Point,
            earnedPoints = decimal.Round(AttemptScoring.QuestionPoints(question, answer, partial), 2, MidpointRounding.ToEven),
            timeMs = answer.TimeMs,
            // To-be T4: lời giải mở cùng điều kiện với đáp án đúng; snapshot v1 không có → null
            explanation = question.Explanation,
            // To-be T15: media của câu, cùng điều kiện mở review
            media = AttemptSnapshotFactory.MediaFor(question, MediaUrlFactory.For(_media, row.UserId))
            };
        }).ToList();
        return Ok(ApiResponse<object>.Ok(new {
            attemptId = row.Id, state = row.State, reviewedFrom = "attemptSnapshot", snapshotVersion = snapshot.Version,
            scoringPolicy = partial ? ScoringPolicies.Partial : ScoringPolicies.AllOrNothing,   // To-be T21
            questions,
            groups = AttemptSnapshotFactory.GroupsForStudent(snapshot, MediaUrlFactory.For(_media, row.UserId))   // To-be T18
        }));
    }

    [HttpPost("/web/exam-schedules/{scheduleId:int}/attempts")]
    public async Task<IActionResult> Start(int scheduleId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] StartAttemptRequest? request = null)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var schedule = await _db.ExamSchedules.Include(x => x.Exam).FirstOrDefaultAsync(x => x.Id == scheduleId);
        if (schedule == null) return NotFound(ApiResponse<string>.Fail("SCHEDULE_NOT_FOUND"));
        if (!await _db.ClassExamSchedules.AnyAsync(link => link.ExamScheduleId == scheduleId &&
            link.Class.Status == 1 && link.Class.ClassUsers.Any(member => member.UserId == userId && member.Status == 1)))
            return Forbid();
        if (!schedule.IsTimeUtc) return Deny("SCHEDULE_TIME_UNKNOWN");
        var now = DateTime.UtcNow;
        var open = await _db.ExamAttempts.Include(x => x.Submission)
            .FirstOrDefaultAsync(x => x.UserId == userId && x.ExamScheduleId == scheduleId && x.State == "inProgress");
        var security = await SecurityOf(scheduleId);   // To-be T25
        if (open != null)
        {
            await FinishIfExpired(open, now);
            string? reissued = null;
            if (open.State == "inProgress")
            {
                var (denied, key) = await CheckDevice(open, security, now, mayIssue: true);
                await Persist(open);
                if (denied != null) { await tx.CommitAsync(); return denied; }
                reissued = key;
            }
            // Commit an expired attempt before evaluating another start. A later request may
            // consume a remaining slot; a limit response must never roll back finalization.
            await tx.CommitAsync();
            return Ok(ApiResponse<object>.Ok(PublicState(open, now, reissued, security.Level)));
        }
        if (schedule.Status != 1 || schedule.Exam.Status != 1 ||
            !AttemptTiming.CanStart(now, schedule.StartTime, schedule.EndTime))
            return Deny("EXAM_NOT_OPEN");
        // Legacy rows cannot safely be paired into attempts. Resolve them before allowing a new start.
        if (await _db.DoingExams.AnyAsync(x => x.UserId == userId && x.ExamScheduleId == scheduleId) ||
            await _db.Submissions.AnyAsync(x => x.UserId == userId && x.ExamScheduleId == scheduleId))
            return Deny("LEGACY_ATTEMPT_RECONCILIATION_REQUIRED");
        if (schedule.Exam.NumberOfRepeat < 1 || schedule.Exam.Duration <= 0 || schedule.Exam.ScoreMethodId.HasValue)
            return Deny("EXAM_CONFIGURATION_INVALID");
        var used = await _db.ExamAttempts.CountAsync(x => x.UserId == userId && x.ExamScheduleId == scheduleId);
        if (used >= schedule.Exam.NumberOfRepeat) return Deny("ATTEMPT_LIMIT_REACHED");
        var variants = await _db.ExamDetails.Where(x => x.ExamId == schedule.ExamId && x.Status == 1)
            .Include(x => x.ExamDetailQuestions).ThenInclude(x => x.Question).ThenInclude(x => x.Answers)
            .Include(x => x.ExamDetailQuestions).ThenInclude(x => x.Question).ThenInclude(x => x.QuestionTags)
            .Include(x => x.ExamDetailQuestions).ThenInclude(x => x.Question).ThenInclude(x => x.QuestionMedia).ThenInclude(x => x.Media)
            // To-be T18: đoạn dùng chung (chữ + media) của câu con
            .Include(x => x.ExamDetailQuestions).ThenInclude(x => x.Question).ThenInclude(x => x.Group!).ThenInclude(x => x.Media).ThenInclude(x => x.Media)
            .AsSplitQuery()
            .OrderBy(x => x.Id).ToListAsync();
        if (variants.Count == 0) return Deny("NO_PUBLISHED_VARIANT");
        // To-be T25 (Q25-5 a): phòng máy — chưa có lượt nên không có nhật ký để gắn; chỉ từ chối
        var ip = ClientIp();
        if (security.Level == IntegrityRules.LevelLab && !IntegrityRules.IsAllowed(ip, security.Networks))
            return StatusCode(403, ApiResponse<string>.Fail("IP_NOT_ALLOWED"));
        AttemptSnapshot snapshot;
        try {
            snapshot = AttemptSnapshotFactory.Create(schedule.Exam, variants[used % variants.Count]);
            AttemptScoring.ValidateConfiguration(snapshot, schedule.Exam.PassMark);
        }
        catch (ArgumentException) { return Deny("EXAM_CONFIGURATION_INVALID"); }
        // To-be T26 (Q26-3/4 a): chụp mức gia hạn hiện tại vào lượt; hạn nộp có thể quá giờ đóng lịch đúng phần cộng thêm
        var extraPercent = await AttemptAccommodation.PercentAsync(_db, userId.Value);
        var deadline = AttemptTiming.Deadline(now, schedule.Exam.Duration, Utc(schedule.EndTime), extraPercent);
        var row = new ExamAttempt {
            Id = Guid.NewGuid(), UserId = userId.Value, ExamScheduleId = scheduleId,
            ExamId = schedule.ExamId, ExamDetailId = snapshot.ExamDetailId,
            StartedAtUtc = now, DeadlineUtc = deadline, Revision = 0, ExtraTimePercent = extraPercent,
            SnapshotJson = JsonSerializer.Serialize(snapshot, Json),
            PassMark = schedule.Exam.PassMark,
            AllowViewResult = schedule.Exam.AllowViewResult == true
        };
        // To-be T25 (Q25-4 a): khóa phiên chỉ lưu hash; trả khóa một lần trong phản hồi
        var sessionKey = IntegrityRules.NewSessionKey();
        row.SessionKeyHash = IntegrityRules.HashSessionKey(sessionKey);
        row.LastIp = IntegrityLog.Ip(ip);
        _db.ExamAttempts.Add(row);
        IntegrityLog.Add(_db, row.Id, "start", ip,
            new { noticeAcknowledged = request?.NoticeAcknowledged == true, securityLevel = security.Level }, null, now);
        await MediaReferenceWriter.AddAsync(_db, "exam", row.Id, snapshot);   // To-be T15
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(PublicState(row, now, sessionKey, security.Level)));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var now = DateTime.UtcNow;
        await FinishIfExpired(row, now);
        var security = await SecurityOf(row.ExamScheduleId);   // To-be T25
        string? issued = null;
        if (row.State == "inProgress")
        {
            var (denied, key) = await CheckDevice(row, security, now, mayIssue: true);
            await Persist(row);
            if (denied != null) { await tx.CommitAsync(); return denied; }
            issued = key;
        }
        await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(PublicState(row, now, issued, security.Level)));
    }

    [HttpGet("{id:guid}/visibility-count")]
    public async Task<IActionResult> VisibilityCount(Guid id)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        if (await Owned(id, userId.Value) == null)
            return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        return Ok(ApiResponse<object>.Ok(new { count = await _db.AttemptVisibilityEvents.CountAsync(x => x.AttemptId == id && x.IsCounted) }));
    }

    [HttpPost("{id:guid}/visibility-hidden")]
    public async Task<IActionResult> VisibilityHidden(Guid id, [FromBody] VisibilityHiddenRequest request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        if (request.EventId == Guid.Empty) return BadRequest(ApiResponse<string>.Fail("INVALID_EVENT_ID"));
        if (!Allow("v", userId.Value)) return TooMany();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var count = await _db.AttemptVisibilityEvents.CountAsync(x => x.AttemptId == id && x.IsCounted);
        if (await _db.AttemptVisibilityEvents.AnyAsync(x => x.AttemptId == id && x.EventId == request.EventId))
        {
            await tx.CommitAsync();
            return Ok(ApiResponse<object>.Ok(new { count, duplicate = true }));
        }
        var now = DateTime.UtcNow;
        if (row.State != "inProgress" || AttemptTiming.IsExpired(now, row.DeadlineUtc))
            return Conflict(ApiResponse<string>.Fail("ATTEMPT_CLOSED"));
        // Simultaneous hidden events from separate tabs count as one event.
        var recent = await _db.AttemptVisibilityEvents.AnyAsync(x => x.AttemptId == id && x.IsCounted &&
            x.RecordedAtUtc >= now.AddSeconds(-1));
        _db.AttemptVisibilityEvents.Add(new AttemptVisibilityEvent
        { AttemptId = id, EventId = request.EventId, RecordedAtUtc = now, IsCounted = !recent });
        // To-be T25 (Q25-3 a): "hidden" ghi cả vào nhật ký liêm chính (cùng EventId), rồi tính lại cờ
        if (!await _db.AttemptIntegrityEvents.AnyAsync(x => x.AttemptId == id && x.EventId == request.EventId))
            _db.AttemptIntegrityEvents.Add(new AttemptIntegrityEvent {
                AttemptId = id, EventId = request.EventId, Kind = "hidden", Source = IntegrityLog.Client,
                RecordedAtUtc = now, Ip = ClientIp(), DetailJson = recent ? "{\"counted\":false}" : null });
        if (!recent) await IntegrityLog.RefreshFlagsAsync(_db, row, _integrity.Thresholds);   // chỉ lần được đếm mới đổi cờ rời tab
        await _db.SaveChangesAsync();
        if (!recent) count++;
        await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(new { count, duplicate = recent }));
    }

    /// <summary>
    /// To-be T25 (Q25-2 a): lô sự kiện trình duyệt (≤ 50; loại trong danh sách trắng; trùng EventId bỏ qua). Nhận khi lượt đang làm
    /// hoặc trong 5 phút sau khi kết thúc (lô gửi muộn lúc nộp). Tối đa MaxClientEvents sự kiện mỗi lượt — phần vượt chỉ đếm.
    /// "hidden" đi qua visibility-hidden (bộ đếm học viên thấy), không nhận ở đây.
    /// </summary>
    [HttpPost("{id:guid}/integrity-events")]
    public async Task<IActionResult> IntegrityEvents(Guid id, [FromBody] IntegrityEventBatch request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        var items = request.Events ?? [];
        if (items.Count > IntegrityRules.MaxBatch) return BadRequest(ApiResponse<string>.Fail("TOO_MANY_EVENTS"));
        if (!Allow("e", userId.Value)) return TooMany();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var now = DateTime.UtcNow;
        await FinishIfExpired(row, now);
        if (row.State != "inProgress" && (row.FinishedAtUtc == null || now - Utc(row.FinishedAtUtc.Value) > LateEventWindow))
        { await tx.CommitAsync(); return Deny("ATTEMPT_CLOSED"); }
        var ip = ClientIp();
        var ids = items.Select(x => x.EventId).Where(x => x != Guid.Empty).Distinct().ToList();
        var known = (await _db.AttemptIntegrityEvents.Where(x => x.AttemptId == id && x.EventId != null && ids.Contains(x.EventId.Value))
            .Select(x => x.EventId!.Value).ToListAsync()).ToHashSet();
        int accepted = 0, duplicate = 0, ignored = 0, overflow = 0; var affectsFlags = false;
        foreach (var item in items)
        {
            if (known.Contains(item.EventId)) { duplicate++; continue; }
            var normalized = item.Kind == "hidden" ? null : IntegrityRules.Normalize(item.EventId, item.Kind, item.At, item.Length,
                item.DurationMs, Utc(row.StartedAtUtc), now);
            if (normalized == null) { ignored++; continue; }
            known.Add(item.EventId);
            if (row.ClientEventCount >= _integrity.MaxClientEvents) { row.ClientEventOverflow++; overflow++; continue; }
            row.ClientEventCount++;
            accepted++;
            affectsFlags |= IntegrityRules.AffectsFlags(normalized.Kind);
            _db.AttemptIntegrityEvents.Add(new AttemptIntegrityEvent {
                AttemptId = id, EventId = normalized.EventId, Kind = normalized.Kind, Source = IntegrityLog.Client,
                ClientAtUtc = normalized.ClientAtUtc, RecordedAtUtc = now, Ip = ip, DetailJson = normalized.DetailJson });
        }
        if (affectsFlags) await IntegrityLog.RefreshFlagsAsync(_db, row, _integrity.Thresholds);   // blur/copy/online… không đổi cờ
        await _db.SaveChangesAsync(); await tx.CommitAsync();
        // To-be T26 (Q26-5 a): trả hạn nộp hiện tại để đồng hồ nhận phần cộng giờ trong ≤ 30 giây
        return Ok(ApiResponse<object>.Ok(new { accepted, duplicate, ignored, overflow,
            deadline = Utc(row.DeadlineUtc), extraMinutesGranted = row.ExtraMinutesGranted }));
    }

    [HttpPut("{id:guid}/answers")]
    public async Task<IActionResult> Save(Guid id, [FromBody] SaveAttemptRequest request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var now = DateTime.UtcNow;
        await FinishIfExpired(row, now);
        if (row.State != "inProgress") { await tx.CommitAsync(); return Deny("ATTEMPT_CLOSED"); }
        var security = await SecurityOf(row.ExamScheduleId);   // To-be T25
        var (denied, _) = await CheckDevice(row, security, now, mayIssue: false);
        if (denied != null) { await Persist(row); await tx.CommitAsync(); return denied; }
        if (request.Revision != row.Revision) return Deny("CONCURRENCY_CONFLICT");
        IReadOnlyList<AttemptAnswerDto> draft;
        try { draft = AttemptSnapshotFactory.ValidateDraft(Snapshot(row), request.Answers); }
        catch (ArgumentException) { return BadRequest(ApiResponse<string>.Fail("INVALID_SELECTION")); }
        // T21 (QT21-5): thời gian làm câu kẹp theo thời gian thực đã trôi (+ ân hạn); câu không gửi giữ giá trị cũ
        draft = AnswerTiming.Clamp(draft, Draft(row), now - row.StartedAtUtc + TimingGrace);
        row.DraftJson = JsonSerializer.Serialize(draft, Json);
        row.Revision++;
        // To-be T25: lưu bài gộp — tối đa 1 sự kiện "save" mỗi 60 giây
        await IntegrityLog.AddThrottledAsync(_db, row.Id, "save", ClientIp(), new { revision = row.Revision }, now, Throttle);
        await Persist(row); await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(PublicState(row, now, null, security.Level)));
    }

    [HttpPost("{id:guid}/submit")]
    public async Task<IActionResult> Submit(Guid id, [FromBody] SubmitAttemptRequest request)
    {
        var userId = Actor(); if (userId == null) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await _guard.AcquireAsync();
        var row = await Owned(id, userId.Value);
        if (row == null) return NotFound(ApiResponse<string>.Fail("ATTEMPT_NOT_FOUND"));
        var now = DateTime.UtcNow;
        await FinishIfExpired(row, now);
        if (row.State == "inProgress")
        {
            var (denied, _) = await CheckDevice(row, await SecurityOf(row.ExamScheduleId), now, mayIssue: false);   // To-be T25
            if (denied != null) { await Persist(row); await tx.CommitAsync(); return denied; }
            if (request.Revision != row.Revision) return Deny("CONCURRENCY_CONFLICT");
            await IntegrityLog.RefreshFlagsAsync(_db, row, _integrity.Thresholds);
            await _finalizer.FinalizeAsync(row, now, false);
        }
        await tx.CommitAsync();
        return Ok(ApiResponse<object>.Ok(PublicState(row, now)));
    }
}

public sealed record SaveAttemptRequest(int Revision, IReadOnlyList<AttemptAnswerDto>? Answers);
public sealed record SubmitAttemptRequest(int Revision);
public sealed record VisibilityHiddenRequest(Guid EventId);
// To-be T25
public sealed record StartAttemptRequest(bool? NoticeAcknowledged);
public sealed record IntegrityEventItem(Guid EventId, string? Kind, DateTime? At, long? Length, long? DurationMs);
public sealed record IntegrityEventBatch(IReadOnlyList<IntegrityEventItem>? Events);
