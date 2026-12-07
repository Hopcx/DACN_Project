param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T26 — runner smoke trình duyệt "gia hạn thời gian + cộng giờ + WCAG 2.2 AA (axe)": học viên (đăng ký thật) + giảng viên;
# môn hai câu, đề 30 phút, lớp có học viên, lịch đang mở (còn 60 phút) gán lớp.
# Chạy ../DACN_FE/tests/accommodationBrowserSmoke.mjs; kiểm DB (hồ sơ gia hạn 50% + audit, lượt thi 50% + 10 phút cộng = hạn 55 phút,
# sự kiện timeExtended + audit, thi thử 50%); dọn theo tag.
# Cần API ở $BaseUrl và Vite https://localhost:5173.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/accommodationBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
function Sql([string]$query) {
    $output = sqlcmd -S . -d $Database -E -No -C -b -I -W -h -1 -f 65001 -Q "SET NOCOUNT ON; IF DB_NAME() <> N'$Database' THROW 51261, 'Wrong database', 1; $query"
    if ($LASTEXITCODE -ne 0) { throw "SQL failed: $($output -join ' ')" }
    return ($output | Out-String).Trim()
}
function Expect($actual, $expected, [string]$case) { if ("$actual" -cne "$expected") { throw "$case expected '$expected', got '$actual'" } }
$tag = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$password = 'Qa7' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(12)).ToLowerInvariant()
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
$csrf = (Invoke-RestMethod "$BaseUrl/web/auth/csrf" -WebSession $session -SkipCertificateCheck).data.csrfToken
function Auth([string]$route, $body) {
    for ($i = 0; $i -lt 6; $i++) {
        $r = Invoke-WebRequest "$BaseUrl/web/auth/$route" -Method Post -WebSession $session -SkipCertificateCheck -SkipHttpErrorCheck `
            -Headers @{ Origin = 'https://localhost:5173'; 'X-CSRF-TOKEN' = $csrf } -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress)
        if ([int]$r.StatusCode -ne 429) { return @{ status = [int]$r.StatusCode; body = ($r.Content | ConvertFrom-Json) } }
        Start-Sleep -Seconds 15
    }
    throw 'Auth rate limit persisted.'
}
$email = "t26feseed$tag@example.invalid"
$seed = [Guid]::Empty; $teacher = [Guid]::NewGuid()
$mail = $null; $subject = 0; $exam = 0; $class = 0
try {
    $r = Auth 'register' @{ fullName = 'T26FE seed'; userName = "t26feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $seed = [Guid](Auth 'login' @{ keyword = $email; password = $password }).body.data.userId
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$teacher',N'T26FE teacher',N't26feteacher$tag',N't26feteacher$tag@example.invalid',PasswordHash,3,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    $teacherEmail = "t26feteacher$tag@example.invalid"

    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$teacher';
INSERT dbo.Subjects(Name,Status) VALUES (N'T26FE mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T26FE $tag cau 1',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @q1 int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T26FE $tag cau 2',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @q2 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q1,N'OK 1',1,1),(@q1,N'Sai 1',0,1),(@q2,N'OK 2',1,1),(@q2,N'Sai 2',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T26FE de $tag',@s,2,3,1,2,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T26FE',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @d int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (@d,@q1,1),(@d,@q2,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T26FE $tag',N'T26FE-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc,SecurityLevel) VALUES
  (@e,N'T26FE s $tag',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,60,SYSUTCDATETIME()),1,1,0);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) VALUES (@class,SCOPE_IDENTITY());
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class);
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]

    $env:DACN_QA_TEACHER_EMAIL = $teacherEmail; $env:DACN_QA_STUDENT_EMAIL = $email
    $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag; $env:DACN_QA_DATABASE = $Database
    Push-Location ../DACN_FE
    try { & node tests/accommodationBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T26 accommodation browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_TEACHER_EMAIL, Env:DACN_QA_STUDENT_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG, Env:DACN_QA_DATABASE -ErrorAction SilentlyContinue
    }
    Expect (Sql "SELECT CONCAT(ExtraTimePercent,'|',CASE WHEN UpdatedBy='$teacher' THEN 'teacher' ELSE 'other' END) FROM dbo.StudentAccommodations WHERE UserId='$seed';") '50|teacher' 'accommodation row'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'accommodation.set' AND EntityId=N'$seed';") '1' 'accommodation audit'
    $attempt = Sql "SELECT Id FROM dbo.ExamAttempts WHERE UserId='$seed' AND ExamId=$exam;"
    Expect (Sql "SELECT CONCAT(ExtraTimePercent,'|',ExtraMinutesGranted,'|',DATEDIFF(second,StartedAtUtc,DeadlineUtc)) FROM dbo.ExamAttempts WHERE Id='$attempt';") '50|10|3300' 'attempt extra + deadline 30+15+10'
    Expect (Sql "SELECT CONCAT((SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'timeExtended' AND ActorUserId='$teacher'
      AND JSON_VALUE(DetailJson,'$.minutes')='10' AND JSON_VALUE(DetailJson,'$.reason')=N'Mất điện phòng thi'),'|',
      (SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'attempt.extend' AND EntityId=N'$attempt'));") '1|1' 'extend event + audit'
    Expect (Sql "SELECT CONCAT(ExtraTimePercent,'|',DATEDIFF(second,CreatedAtUtc,DeadlineUtc)) FROM dbo.PracticeSessions WHERE UserId='$seed' AND Kind=N'mock';") '50|480' 'mock 5 + 3 minutes'
    Write-Output "TOBE_T26_ACCOMMODATION_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $teacher) | ForEach-Object { "'$_'" }) -join ','
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);
      DELETE dbo.StudentAccommodations WHERE UserId IN ($users) OR UpdatedBy IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.AttemptIntegrityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.MediaReferences WHERE SourceId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't26feseed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
