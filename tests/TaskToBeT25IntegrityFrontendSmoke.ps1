param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T25 — runner smoke trình duyệt "nhật ký liêm chính + khóa phiên": học viên (đăng ký thật) + giảng viên + admin; môn một câu,
# lớp có học viên; phòng R (chưa khai dải mạng); lịch "Phòng máy" đang mở gắn phòng R + lịch nháp (mức Thường, phòng R, chưa gán lớp).
# Chạy ../DACN_FE/tests/integrityBrowserSmoke.mjs; kiểm DB (sự kiện start có xác nhận thông báo, dán chỉ độ dài, otherDevice, rebound
# kèm audit, khóa mới sau khi mở khóa, lịch nháp mức 1, dải mạng phòng chuẩn hóa); dọn theo tag.
# Cần API ở $BaseUrl và Vite https://localhost:5173.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/integrityBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
function Sql([string]$query) {
    $output = sqlcmd -S . -d $Database -E -No -C -b -I -W -h -1 -f 65001 -Q "SET NOCOUNT ON; IF DB_NAME() <> N'$Database' THROW 51241, 'Wrong database', 1; $query"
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
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T25FE $name',N't25fe$name$tag',N't25fe$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t25fe$name$tag@example.invalid"
}
$email = "t25feseed$tag@example.invalid"
$seed = [Guid]::Empty; $admin = [Guid]::NewGuid(); $teacher = [Guid]::NewGuid()
$mail = $null; $subject = 0; $exam = 0; $class = 0; $room = 0
try {
    $r = Auth 'register' @{ fullName = 'T25FE seed'; userName = "t25feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $seed = [Guid](Auth 'login' @{ keyword = $email; password = $password }).body.data.userId
    $adminEmail = CloneUser $admin 1 'admin' $seed
    $teacherEmail = CloneUser $teacher 3 'teacher' $seed

    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$admin';
INSERT dbo.Subjects(Name,Status) VALUES (N'T25FE mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T25FE $tag cau 1',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @q int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK',1,1),(@q,N'D1',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T25FE de $tag',@s,1,3,1,1,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T25FE',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (SCOPE_IDENTITY(),@q,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T25FE $tag',N'T25FE-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1);
INSERT dbo.Rooms(Name,Capacity,Address,Status) VALUES (N'T25FE phong $tag',30,N'QA',1); DECLARE @r int=SCOPE_IDENTITY();
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc,SecurityLevel,RoomId) VALUES
  (@e,N'T25FE sLab $tag',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,40,SYSUTCDATETIME()),1,1,1,@r),
  (@e,N'T25FE sD $tag',DATEADD(day,30,SYSUTCDATETIME()),DATEADD(day,31,SYSUTCDATETIME()),2,1,0,@r);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25FE sLab $tag';
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@r,'|',(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25FE sD $tag'));
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $room = [int]$p[3]; $sD = [int]$p[4]

    $env:DACN_QA_ADMIN_EMAIL = $adminEmail; $env:DACN_QA_TEACHER_EMAIL = $teacherEmail; $env:DACN_QA_STUDENT_EMAIL = $email
    $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag; $env:DACN_QA_DATABASE = $Database
    Push-Location ../DACN_FE
    try { & node tests/integrityBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T25 integrity browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_ADMIN_EMAIL, Env:DACN_QA_TEACHER_EMAIL, Env:DACN_QA_STUDENT_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG,
            Env:DACN_QA_DATABASE -ErrorAction SilentlyContinue
    }
    $attempt = Sql "SELECT Id FROM dbo.ExamAttempts WHERE UserId='$seed' AND ExamId=$exam;"
    Expect (Sql "SELECT JSON_VALUE(DetailJson,'$.noticeAcknowledged') FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'start' AND JSON_VALUE(DetailJson,'$.resumed') IS NULL;") 'true' 'notice acknowledged on start'
    Expect (Sql "SELECT DetailJson FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'paste';") '{"length":7}' 'paste length only'
    Expect (Sql "SELECT CONCAT((SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'otherDevice'),'|',
      (SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'rebound' AND ActorUserId='$teacher'),'|',
      (SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'integrity.rebind' AND EntityId=N'$attempt'),'|',
      (SELECT CASE WHEN SessionKeyHash IS NULL THEN 'nokey' ELSE 'key' END FROM dbo.ExamAttempts WHERE Id='$attempt'),'|',
      (SELECT IntegrityFlags FROM dbo.ExamAttempts WHERE Id='$attempt'));") '1|1|1|key|otherDevice,paste' 'lock, rebind, new key, flags'
    Expect (Sql "SELECT CONCAT((SELECT SecurityLevel FROM dbo.ExamSchedules WHERE Id=$sD),'|',(SELECT AllowedNetworks FROM dbo.Rooms WHERE Id=$room));") '1|10.20.0.0/16' 'draft level + room networks'
    Write-Output "TOBE_T25_INTEGRITY_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $teacher, $admin) | ForEach-Object { "'$_'" }) -join ','
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.AttemptIntegrityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.MediaReferences WHERE SourceId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($room -gt 0) { Clean "DELETE dbo.Rooms WHERE Id=$room;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't25feseed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
