using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Project.Application.Common;
using Project.Application.Services;
using Project.Infrastructure.Persistence;

namespace Project.Api.Controllers;

[ApiController]
[Authorize(Policy = "Student")]
[Route("web/student/schedules")]
public class StudentScheduleController : ControllerBase
{
    private readonly ProjectDACNDbContext _db;
    public StudentScheduleController(ProjectDACNDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> Mine()
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();

        var rows = await _db.ExamSchedules.AsNoTracking()
            .Where(schedule => schedule.Status == 1 && schedule.ClassExamSchedules.Any(link =>
                link.Class.Status == 1 && link.Class.ClassUsers.Any(member =>
                    member.UserId == userId && member.Status == 1)))
            .OrderBy(schedule => schedule.StartTime).ThenBy(schedule => schedule.Id)
            .Select(schedule => new {
                Schedule = schedule,
                RoomName = schedule.Room != null ? schedule.Room.Name : null,
                SubjectName = schedule.Subject != null ? schedule.Subject.Name
                    : schedule.Exam.Subject != null ? schedule.Exam.Subject.Name : null,
                ExamName = schedule.Exam.Name,
                schedule.Exam.NumberOfRepeat,
                Duration = schedule.Exam.Duration,   // To-be T26
                // Chỉ tên các lớp mà chính học viên là thành viên đã duyệt.
                ClassNames = schedule.ClassExamSchedules
                    .Where(link => link.Class.Status == 1 && link.Class.ClassUsers.Any(member =>
                        member.UserId == userId && member.Status == 1))
                    .Select(link => link.Class.Name).ToList()
            })
            .ToListAsync();
        var scheduleIds = rows.Select(x => x.Schedule.Id).ToArray();
        var lastAttempts = await _db.ExamAttempts.AsNoTracking()
            .Where(x => x.UserId == userId && scheduleIds.Contains(x.ExamScheduleId))
            .OrderByDescending(x => x.StartedAtUtc)
            .Select(x => new { x.Id, x.ExamScheduleId, x.State, x.DeadlineUtc, x.ExtraTimePercent, x.ExtraMinutesGranted })
            .ToListAsync();
        var latestBySchedule = lastAttempts.GroupBy(x => x.ExamScheduleId)
            .ToDictionary(x => x.Key, x => x.First());
        var usedBySchedule = lastAttempts.GroupBy(x => x.ExamScheduleId).ToDictionary(x => x.Key, x => x.Count());
        var serverNow = DateTime.UtcNow;
        // To-be T26 (Q26-6 a): mức gia hạn hiện tại của học viên → số phút cộng thêm hiển thị trên lịch
        var extraPercent = await _db.StudentAccommodations.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => x.ExtraTimePercent).FirstOrDefaultAsync();
        var result = rows.Select(x => {
            latestBySchedule.TryGetValue(x.Schedule.Id, out var last);
            // Review T26 #5: lượt đang làm → mức đã chụp lúc bắt đầu + số phút giáo viên đã cộng (không theo hồ sơ hiện tại)
            var open = last is { State: "inProgress" };
            var percent = open ? last!.ExtraTimePercent : extraPercent;
            var minutes = (x.Duration > 0 ? AttemptTiming.ExtraMinutes(x.Duration, percent) : 0) + (open ? last!.ExtraMinutesGranted : 0);
            return new StudentScheduleDto(x.Schedule.Id, x.Schedule.Title,
            x.Schedule.IsTimeUtc ? DateTime.SpecifyKind(x.Schedule.StartTime, DateTimeKind.Utc) : x.Schedule.StartTime,
            x.Schedule.IsTimeUtc ? DateTime.SpecifyKind(x.Schedule.EndTime, DateTimeKind.Utc) : x.Schedule.EndTime,
            x.Schedule.IsTimeUtc ? "utc" : "unknown", x.Schedule.Status, x.Schedule.RoomId,
            x.RoomName, x.SubjectName, serverNow,
            !x.Schedule.IsTimeUtc ? "unknown" : serverNow < x.Schedule.StartTime ? "upcoming" :
                serverNow < x.Schedule.EndTime ? "open"
                // To-be T26 (Q26-3 a): lượt được gia hạn còn hạn sau giờ đóng lịch → vẫn "open" để học viên làm tiếp
                : last != null && last.State == "inProgress" && serverNow < last.DeadlineUtc ? "open" : "ended",
            last?.Id, last == null ? null : last.State == "inProgress" && serverNow >= last.DeadlineUtc ? "timedOut" : last.State,
            x.ExamName, x.ClassNames, x.NumberOfRepeat, usedBySchedule.GetValueOrDefault(x.Schedule.Id),
            x.Schedule.SecurityLevel,   // To-be T25
            x.Duration, percent, minutes);   // To-be T26
        }).ToList();
        return Ok(ApiResponse<List<StudentScheduleDto>>.Ok(result));
    }
}

public record StudentScheduleDto(int Id, string? Title, DateTime StartTime, DateTime EndTime,
    string TimeZoneStatus, byte? Status, int? RoomId, string? RoomName, string? SubjectName,
    DateTime ServerNow, string ScheduleState, Guid? LatestAttemptId, string? LatestAttemptState,
    string ExamName, IReadOnlyList<string> ClassNames, int NumberOfRepeat, int UsedAttempts,
    byte SecurityLevel = 0,   // To-be T25: 0 Thường, 1 Phòng máy
    int DurationMinutes = 0, int ExtraTimePercent = 0, int ExtraMinutes = 0);   // To-be T26
