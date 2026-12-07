using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Api.Services;
using Project.Application.Common;
using Project.Application.Services;
using Project.Infrastructure.Persistence;

namespace Project.Api.Controllers;

[ApiController]
[Authorize(Policy = "Teacher")]
[Route("web/teacher/classes")]
public class TeacherClassController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    private readonly ClassMembershipStore _membership;
    private readonly ClassRankingQuery _ranking;
    private readonly ClassReportQuery _report;
    private readonly AuditWriter _audit;
    private readonly ItemAnalysisQuery _items;
    private readonly MisconceptionQuery _misconceptions;   // To-be T24

    public TeacherClassController(ProjectDACNDbContext db, ClassMembershipStore membership, ClassRankingQuery ranking,
        ClassReportQuery report, AuditWriter audit, ItemAnalysisQuery items, MisconceptionQuery misconceptions)
    { _db = db; _membership = membership; _ranking = ranking; _report = report; _audit = audit; _items = items; _misconceptions = misconceptions; }

    private bool TryTeacher(out Guid teacherId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out teacherId);

    [HttpGet]
    public async Task<IActionResult> Mine()
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        var rows = await _db.Classes.AsNoTracking().Where(x => IsAdmin || x.TeacherId == teacherId)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Name, x.ClassCode, x.Description, x.Capacity,
                x.SubjectId, SubjectName = x.Subject != null ? x.Subject.Name : null, x.Status })
            .ToListAsync();
        return Ok(ApiResponse<object>.Ok(rows));
    }

    [HttpGet("{classId:int}/members")]
    public async Task<IActionResult> Members(int classId)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var rows = await _db.ClassUsers.AsNoTracking().Where(x => x.ClassId == classId)
            .OrderBy(x => x.Status).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.ClassId, x.UserId, x.Status,
                x.User.FullName, x.User.Email })
            .ToListAsync();
        return Ok(ApiResponse<object>.Ok(rows));
    }

    // Exact email only, scoped to a class owned by this teacher. No global directory.
    [HttpGet("{classId:int}/students/lookup")]
    public async Task<IActionResult> Lookup(int classId, [FromQuery] string email)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var normalized = email?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) || !new EmailAddressAttribute().IsValid(normalized))
            return BadRequest(ApiResponse<string>.Fail("Email không hợp lệ"));
        var student = await _db.Users.AsNoTracking()
            .Where(x => x.Email == normalized && x.LevelId == 4 && x.Status == 1 && x.EmailVerifiedAt != null)
            .Select(x => new { x.Id, x.FullName, x.Email }).FirstOrDefaultAsync();
        return student == null ? NotFound(ApiResponse<string>.Fail("Không tìm thấy học viên đã xác minh email"))
            : Ok(ApiResponse<object>.Ok(student));
    }

    [HttpPost("{classId:int}/members")]
    public async Task<IActionResult> Add(int classId, [FromBody] TeacherAddStudentRequest request)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var normalized = request.Email?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) || !new EmailAddressAttribute().IsValid(normalized))
            return BadRequest(ApiResponse<string>.Fail("Email không hợp lệ"));
        var studentId = await _db.Users.AsNoTracking()
            .Where(x => x.Email == normalized && x.LevelId == 4 && x.Status == 1 && x.EmailVerifiedAt != null)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync();
        if (studentId == null) return NotFound(ApiResponse<string>.Fail("Không tìm thấy học viên đã xác minh email"));
        return WriteResult(await _membership.JoinAsync(classId, studentId.Value, true, teacherId: Scope(teacherId)), true);
    }

    [HttpPost("{classId:int}/members/{membershipId:int}/approve")]
    public async Task<IActionResult> Approve(int classId, int membershipId)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        if (!await _db.ClassUsers.AnyAsync(x => x.Id == membershipId && x.ClassId == classId))
            return NotFound(ApiResponse<string>.Fail("Thành viên không tồn tại"));
        return WriteResult(await _membership.ApproveAsync(membershipId, Scope(teacherId)), false);
    }

    [HttpDelete("{classId:int}/members/{membershipId:int}")]
    public async Task<IActionResult> Remove(int classId, int membershipId)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var studentId = await _db.ClassUsers.AsNoTracking()
            .Where(x => x.Id == membershipId && x.ClassId == classId)
            .Select(x => (Guid?)x.UserId).FirstOrDefaultAsync();
        if (studentId == null) return NotFound(ApiResponse<string>.Fail("Thành viên không tồn tại"));
        return WriteResult(await _membership.RemoveAsync(classId, studentId.Value, Scope(teacherId)), false);
    }

    // Read-only: schedules assigned to a class this teacher owns.
    [HttpGet("{classId:int}/schedules")]
    public async Task<IActionResult> Schedules(int classId)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var rows = await _db.ClassExamSchedules.AsNoTracking().Where(x => x.ClassId == classId)
            .OrderBy(x => x.ExamSchedule.StartTime).ThenBy(x => x.Id)
            .Select(x => new
            {
                id = x.ExamScheduleId, title = x.ExamSchedule.Title, examName = x.ExamSchedule.Exam.Name,
                subjectName = x.ExamSchedule.Subject != null ? x.ExamSchedule.Subject.Name : null,
                roomName = x.ExamSchedule.Room != null ? x.ExamSchedule.Room.Name : null,
                startTime = x.ExamSchedule.StartTime, endTime = x.ExamSchedule.EndTime,
                timeZoneStatus = x.ExamSchedule.IsTimeUtc ? "utc" : "unknown", status = x.ExamSchedule.Status
            }).ToListAsync();
        return Ok(ApiResponse<object>.Ok(rows));
    }

    // Read-only results of approved members in schedules assigned to this teacher's class.
    // Scores only; question/answer review is never exposed here. Voided attempts show no score.
    [HttpGet("{classId:int}/results")]
    public async Task<IActionResult> Results(int classId)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var rows = await (from a in _db.ExamAttempts.AsNoTracking()
                          join cs in _db.ClassExamSchedules.AsNoTracking() on a.ExamScheduleId equals cs.ExamScheduleId
                          join cu in _db.ClassUsers.AsNoTracking() on new { cs.ClassId, a.UserId } equals new { cu.ClassId, cu.UserId }
                          where cs.ClassId == classId && cu.Status == 1
                          orderby a.StartedAtUtc descending
                          select new
                          {
                              attemptId = a.Id, studentName = cu.User.FullName, studentEmail = cu.User.Email,
                              scheduleTitle = cs.ExamSchedule.Title, examName = cs.ExamSchedule.Exam.Name,
                              startedAt = a.StartedAtUtc, submittedAt = a.Submission != null ? (DateTime?)a.Submission.SubmittedAtUtc : null,
                              state = a.Submission != null && a.Submission.VoidedAtUtc != null ? "voided" : a.State,
                              totalMark = a.Submission != null && a.Submission.VoidedAtUtc == null ? (decimal?)a.Submission.TotalMark : null,
                              isPassed = a.Submission != null && a.Submission.VoidedAtUtc == null ? (bool?)a.Submission.IsPassed : null
                          }).Take(500).ToListAsync();
        var data = rows.Select(r => new
        {
            r.attemptId, r.studentName, r.studentEmail, r.scheduleTitle, r.examName,
            startedAt = DateTime.SpecifyKind(r.startedAt, DateTimeKind.Utc),
            submittedAt = r.submittedAt.HasValue ? (DateTime?)DateTime.SpecifyKind(r.submittedAt.Value, DateTimeKind.Utc) : null,
            r.state, r.totalMark, r.isPassed
        });
        return Ok(ApiResponse<object>.Ok(data));
    }

    // To-be T10 (Q8, Q13b): bảng xếp hạng đầy đủ của lớp — chỉ giảng viên của lớp và Admin. Chỉ điểm bài thi,
    // không câu hỏi/đáp án. Top/Bottom chỉ khi lớp có ≥ 5 học viên có điểm.
    [HttpGet("{classId:int}/ranking")]
    public async Task<IActionResult> Ranking(int classId, CancellationToken ct)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var data = await _ranking.LoadAsync(classId, ct);
        if (data == null) return UnprocessableEntity(ApiResponse<string>.Fail("CLASS_TOO_LARGE"));
        var counted = data.Schedules.Where(x => x.Counted).ToList();
        var byUser = data.Result.Rows.ToDictionary(x => x.UserId);
        var students = data.Members.Select(m => (m, r: byUser[m.UserId]))
            .OrderBy(x => x.r.Rank ?? int.MaxValue).ThenBy(x => x.m.FullName).ThenBy(x => x.m.UserName)
            .Select(x => new
            {
                userId = x.m.UserId, userName = x.m.UserName, fullName = x.m.FullName, email = x.m.Email,
                rank = x.r.Rank, total = x.r.Total, attemptedCount = x.r.AttemptedCount, scheduleCount = counted.Count,
                passedCount = x.r.PassedCount, group = x.r.Group,
                scores = counted.Select(s => new { scheduleId = s.Id, score = x.r.Scores[s.Id] }).ToList()
            }).ToList();
        return Ok(ApiResponse<object>.Ok(new
        {
            scope = "classExamSchedulesOnly", scale = 10, scoreMethod = "highestAttempt", absentScore = 0,
            minScoredForRanking = ClassRanking.MinScoredForRanking, scoredCount = data.Result.ScoredCount,
            rankingVisible = data.Result.RankingVisible, skippedAttempts = data.Result.SkippedAttempts,
            serverNow = data.ServerNow,
            schedules = counted.Select(s => new { id = s.Id, title = s.Title, examName = s.ExamName, endTime = s.EndTime }),
            notCounted = data.Schedules.Where(x => !x.Counted).Select(s => new
                { id = s.Id, title = s.Title, examName = s.ExamName, endTime = s.EndTime,
                  timeZoneStatus = s.IsTimeUtc ? "utc" : "unknown", reason = s.NotCountedReason }),
            students
        }));
    }

    // To-be T12 (Q13b): báo cáo lớp — theo chương (tỉ lệ đúng, học viên "Yếu") và câu hay sai (đáp án nhiễu). Chỉ bài thi,
    // lượt được tính của xếp hạng; không trả đáp án đúng. Quyền như ranking.
    [HttpGet("{classId:int}/analysis")]
    public async Task<IActionResult> Analysis(int classId, CancellationToken ct)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var data = await _report.LoadAsync(classId, ct);
        return data == null ? UnprocessableEntity(ApiResponse<string>.Fail("CLASS_TOO_LARGE")) : Ok(ApiResponse<object>.Ok(data));
    }

    // To-be T22 (Q22-2/3/4): chất lượng câu hỏi của lớp — p + Wilson, point-biserial, D, phương án nhiễu theo nhóm trên/dưới, cờ.
    // Chỉ bài thi, lượt được tính như báo cáo lớp; scheduleId (tùy chọn) phải là lịch được tính của lớp. Không trả đáp án đúng.
    [HttpGet("{classId:int}/item-analysis")]
    public async Task<IActionResult> ItemQuality(int classId, [FromQuery] int? scheduleId, CancellationToken ct)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var load = await _items.LoadClassAsync(classId, scheduleId, ct);
        return load.Error switch
        {
            null => Ok(ApiResponse<object>.Ok(load.View!)),
            "SCHEDULE_NOT_COUNTED" => NotFound(ApiResponse<string>.Fail(load.Error)),
            _ => UnprocessableEntity(ApiResponse<string>.Fail(load.Error)),
        };
    }

    // To-be T24 (Q24-4 a): "Hiểu sai thường gặp" — cùng lượt được tính của báo cáo lớp, lọc một lịch được tính nếu có scheduleId.
    // Quyền như báo cáo lớp. Không trả đáp án đúng.
    [HttpGet("{classId:int}/misconceptions")]
    public async Task<IActionResult> Misconceptions(int classId, [FromQuery] int? scheduleId, CancellationToken ct)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var load = await _misconceptions.LoadClassAsync(classId, scheduleId, ct);
        return load.Error switch
        {
            null => Ok(ApiResponse<object>.Ok(load.View!)),
            "SCHEDULE_NOT_COUNTED" => NotFound(ApiResponse<string>.Fail(load.Error)),
            _ => UnprocessableEntity(ApiResponse<string>.Fail(load.Error)),
        };
    }

    // To-be T13 (Q14): xuất báo cáo lớp ra Excel (4 sheet). Quyền như ranking/analysis. Audit trước khi trả file —
    // ghi audit lỗi thì 500 và không có file. File chứa dữ liệu cá nhân học viên, không chứa đáp án đúng.
    // Review T13: chặn sau khi dựng file (phòng hờ); giới hạn bộ nhớ thật là ClassRankingQuery.MaxMembers/MaxSchedules (500 × 200),
    // ứng với file nén cỡ vài MB.
    public const int MaxReportBytes = 10 * 1024 * 1024;

    [HttpGet("{classId:int}/report.xlsx")]
    public async Task<IActionResult> ExportReport(int classId, CancellationToken ct)
    {
        if (!TryTeacher(out var teacherId)) return Unauthorized();
        if (!await OwnsAsync(classId, teacherId)) return NotFound(ApiResponse<string>.Fail("Lớp không tồn tại"));
        var report = await _report.LoadAsync(classId, ct);
        if (report == null) return UnprocessableEntity(ApiResponse<string>.Fail("CLASS_TOO_LARGE"));
        var cls = await _db.Classes.AsNoTracking().Where(x => x.Id == classId)
            .Select(x => new { x.Name, x.ClassCode, Subject = x.Subject != null ? x.Subject.Name : null }).FirstAsync(ct);
        var exporter = await _db.Users.AsNoTracking().Where(x => x.Id == teacherId)
            .Select(x => x.FullName + " (" + x.UserName + ")").FirstOrDefaultAsync(ct) ?? teacherId.ToString();
        var now = DateTime.UtcNow;
        // To-be T22: thêm sheet "Chất lượng câu hỏi" (mọi lịch được tính) và "Theo tag"
        // Review T22 (3/8): dùng lại dữ liệu xếp hạng của báo cáo và bỏ qua cache — mọi sheet cùng một thời điểm
        var items = (await _items.LoadClassAsync(classId, null, ct, report.Ranking, useCache: false)).View;
        // To-be T24: sheet "Hiểu sai thường gặp" (mọi lịch được tính, cùng dữ liệu xếp hạng)
        var misconceptions = (await _misconceptions.LoadClassAsync(classId, null, ct, report.Ranking)).View;
        // To-be T25 (Q25-10 a): cột "Cần xem" + "Số lần rời tab" trên đúng các lượt được tính xếp hạng
        var chosen = report.Ranking.ChosenAttempts.ToList();
        var chosenIds = chosen.Select(x => x.Value).ToList();
        var flagged = await _db.ExamAttempts.AsNoTracking().Where(x => chosenIds.Contains(x.Id))
            .Select(x => new { x.Id, Flagged = x.IntegrityFlags != null,
                Tabs = _db.AttemptVisibilityEvents.Count(v => v.AttemptId == x.Id && v.IsCounted) })
            .ToDictionaryAsync(x => x.Id, ct);
        var integrity = chosen.GroupBy(x => x.Key.UserId).ToDictionary(g => g.Key, g => new RankingIntegrity(
            g.Count(x => flagged.GetValueOrDefault(x.Value)?.Flagged == true), g.Sum(x => flagged.GetValueOrDefault(x.Value)?.Tabs ?? 0)));
        var bytes = XlsxWriter.Write(ClassReportExport.Build(report, new ClassReportExportInfo(cls.Name, cls.ClassCode, cls.Subject, exporter, now), items, misconceptions, integrity));
        if (bytes.Length > MaxReportBytes) return Conflict(ApiResponse<string>.Fail("EXPORT_TOO_LARGE"));
        var students = report.Ranking.Members.Count;
        _audit.Add(User, "class.report.export", "Class", classId.ToString(),
            $"Xuất báo cáo lớp {cls.ClassCode}: {students} học viên, {report.ScheduleCount} lịch được tính, " +
            $"{report.Chapters.Count} chương, {report.HardQuestions.Count} câu hay sai");
        await _db.SaveChangesAsync(ct);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ClassReportExport.FileName(cls.ClassCode, now));
    }

    // Admin (level 1) là quyền cao nhất: thao tác được trên mọi lớp, không bị giới hạn theo giảng viên phụ trách.
    private bool IsAdmin => User.HasClaim("level_id", "1");
    private Guid? Scope(Guid teacherId) => IsAdmin ? null : teacherId;

    private Task<bool> OwnsAsync(int classId, Guid teacherId) =>
        _db.Classes.AnyAsync(x => x.Id == classId && (IsAdmin || x.TeacherId == teacherId));

    private IActionResult WriteResult(MembershipResult result, bool created) => result.Outcome switch
    {
        MembershipOutcome.Created when created => Created("", ApiResponse<object>.Ok(MemberDto(result))),
        MembershipOutcome.Updated or MembershipOutcome.Removed => Ok(ApiResponse<object>.Ok(MemberDto(result))),
        MembershipOutcome.ForbiddenOwner => NotFound(ApiResponse<string>.Fail("Lớp không tồn tại")),
        MembershipOutcome.MissingClass or MembershipOutcome.MissingMembership => NotFound(ApiResponse<string>.Fail("Lớp hoặc thành viên không tồn tại")),
        MembershipOutcome.MissingStudent => BadRequest(ApiResponse<string>.Fail("Tài khoản học viên không hợp lệ")),
        MembershipOutcome.InactiveClass => Conflict(ApiResponse<string>.Fail("Lớp không hoạt động")),
        MembershipOutcome.Duplicate => Conflict(ApiResponse<string>.Fail("Học viên đã có trong lớp")),
        MembershipOutcome.Full => Conflict(ApiResponse<string>.Fail("Lớp đã đủ sĩ số")),
        MembershipOutcome.ScheduleConflict => Conflict(ApiResponse<string>.Fail("Học viên đã có lịch thi giao nhau ở lớp khác")),
        _ => Conflict(ApiResponse<string>.Fail("Trạng thái thành viên không hợp lệ"))
    };

    private static object MemberDto(MembershipResult result) => new
    { result.Member!.Id, result.Member.ClassId, result.Member.UserId, result.Member.Status };
}

public sealed class TeacherAddStudentRequest
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;
}
