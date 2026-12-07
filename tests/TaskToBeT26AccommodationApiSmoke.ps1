# To-be T26 - Gia han thoi gian theo hoc vien + cong gio khi co su co + mo ta anh: ho so gia han (giao vien lop / admin),
#   han nop qua gio dong lich dung phan cong them, chup muc vao luot, cong gio (gioi han, quyen, su kien), cong xem lai cho
#   luot duoc gia han, thi thu nhan thoi luong, alt text bat buoc cho anh moi.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development) trỏ vào DB bản sao đã áp migration T26. Chỉ ghi bản sao; dọn trong finally.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
$mediaRoot = [IO.Path]::GetFullPath((Join-Path (Get-Location) 'dacn-media-dev'))
function Sql([string]$query) {
    $output = sqlcmd -S . -d $Database -E -No -C -b -I -f 65001 -W -h -1 -Q "SET NOCOUNT ON; IF DB_NAME() <> N'$Database' THROW 51241, 'Wrong database', 1; $query"
    if ($LASTEXITCODE -ne 0) { throw "SQL failed: $($output -join ' ')" }
    return ($output | Out-String).Trim()
}
$tag = [Guid]::NewGuid().ToString('N').Substring(0, 8)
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
function Call([string]$method, [string]$url, [string]$token = '', $json = $null, [string]$key = $null, $form = $null) {
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true; Headers = @{} }
    if ($token) { $p.Headers.Authorization = "Bearer $token" }
    if ($key) { $p.Headers['X-Attempt-Session'] = $key }
    if ($null -ne $json) { $p.ContentType = 'application/json; charset=utf-8'; $p.Body = [Text.Encoding]::UTF8.GetBytes(($json | ConvertTo-Json -Compress -Depth 8)) }
    if ($null -ne $form) { $p.Form = $form }
    $r = Invoke-WebRequest @p
    $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    $isJson = "$($r.Headers['Content-Type'])" -match 'json'
    return @{ status = [int]$r.StatusCode; body = if ($text -and $isJson) { $text | ConvertFrom-Json } else { $null }; text = $text }
}
function Expect($actual, $expected, [string]$case) { if ("$actual" -cne "$expected") { throw "$case expected '$expected', got '$actual'" } }
function Pass([string]$case) { Write-Output "  PASS $case" }
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T26 $name',N't26$name$tag',N't26$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t26$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }
# Phút giữa hạn nộp của lượt và giờ đóng lịch (giây chính xác từ DB)
function OverEnd([Guid]$attempt) { return [int](Sql "SELECT DATEDIFF(second,s.EndTime,a.DeadlineUtc) FROM dbo.ExamAttempts a JOIN dbo.ExamSchedules s ON s.Id=a.ExamScheduleId WHERE a.Id='$attempt';") }
function Answer($state) { return @{ revision = $state.revision; answers = @(@{ questionId = @($state.questions)[0].id; selectedAnswerIds = @(@(@($state.questions)[0].options)[0].id) }) } }

$work = Join-Path ([IO.Path]::GetTempPath()) "dacn-t26-$tag"; New-Item -ItemType Directory -Force $work | Out-Null
$png = Join-Path $work 'a.png'
[IO.File]::WriteAllBytes($png, [byte[]]((0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A,0,0,0,13,0x49,0x48,0x44,0x52,0,0,0,32,0,0,0,32) +
    [Security.Cryptography.RandomNumberGenerator]::GetBytes(64)))

$seed = [Guid]::Empty; $student1 = [Guid]::NewGuid(); $teacher = [Guid]::NewGuid(); $teacher2 = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $mail = $null
$subject = 0; $exam = 0; $class = 0; $mediaId = $null; $freeQ = 0
try {
    $email = "t26seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T26 s0'; userName = "t26seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS0 = [string]$login.body.data.accessToken
    $tokenS1 = LoginToken (CloneUser $student1 4 's1' $seed)
    $tokenT = LoginToken (CloneUser $teacher 3 'teacher' $seed)
    $tokenT2 = LoginToken (CloneUser $teacher2 3 'other' $seed)
    $tokenA = LoginToken (CloneUser $admin 1 'admin' $seed)

    # Đề 1 câu, thời lượng 30 phút. Lớp của T: S0, S1. sLate: mở từ 60 phút trước, đóng sau 10 phút (vào muộn).
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$admin';
INSERT dbo.Subjects(Name,Status) VALUES (N'T26 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T26 $tag cau 1',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @q int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK',1,1),(@q,N'D1',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T26 $tag cau tu do',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @free int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@free,N'OK',1,1),(@free,N'D1',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T26 de $tag',@s,1,3,1,1,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T26',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (SCOPE_IDENTITY(),@q,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T26 $tag',N'T26-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1),(@class,'$student1',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc,SecurityLevel) VALUES
  (@e,N'T26 sLate',DATEADD(minute,-60,SYSUTCDATETIME()),DATEADD(minute,10,SYSUTCDATETIME()),1,1,0);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e;
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e),'|',@q,'|',@free);
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $sLate = [int]$p[3]; $examQ = [int]$p[4]; $freeQ = [int]$p[5]

    Write-Output '== Hồ sơ gia hạn (Q26-1/2/6)'
    $acc = "/web/teacher/classes/$class/accommodations"
    Expect (Call 'GET' $acc $tokenS0).status 403 'student cannot list'
    Expect (Call 'GET' $acc $tokenT2).status 404 'other teacher'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 30 }).body.message 'INVALID_EXTRA_TIME' 'percent 30'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{}).body.message 'INVALID_EXTRA_TIME' 'missing percent'
    Expect (Call 'PUT' "$acc/$teacher2" $tokenT @{ extraTimePercent = 50 }).body.message 'STUDENT_NOT_IN_CLASS' 'non-member'
    Expect (Call 'PUT' "$acc/$student1" $tokenT2 @{ extraTimePercent = 50 }).status 404 'other teacher cannot set'
    $set = Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 50 }
    Expect "$($set.status)|$($set.body.data.extraTimePercent)|$($set.body.data.changed)" '200|50|True' 'set 50'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 50 }).body.data.changed 'False' 'idempotent'
    $list = (Call 'GET' $acc $tokenT).body.data
    Expect "$(@($list.items).Count)|$((@($list.items | Where-Object userId -eq "$student1"))[0].extraTimePercent)|$(@($list.levels) -join ',')" '2|50|0,25,50,100' 'list'
    Expect (Call 'GET' $acc $tokenA).status 200 'admin any class'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'accommodation.set';") 1 'one audit (no-op not logged)'
    # Review T26 #2: giáo viên khác thêm học viên vào lớp mình cũng không ghi đè được mức người khác đã đặt; admin thì được
    $class2 = [int](Sql "INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T26o $tag',N'T26o-$tag',10,'$teacher2',$subject,1);
      DECLARE @c int=SCOPE_IDENTITY(); INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@c,'$student1',1); SELECT @c;")
    $acc2 = "/web/teacher/classes/$class2/accommodations"
    Expect ((@((Call 'GET' $acc2 $tokenT2).body.data.items) | Where-Object userId -eq "$student1")[0].editable) 'False' 'other teacher sees locked'
    $deny = Call 'PUT' "$acc2/$student1" $tokenT2 @{ extraTimePercent = 0 }
    Expect "$($deny.status)|$($deny.body.message)" '403|ACCOMMODATION_SET_BY_OTHER' 'other teacher cannot override'
    Expect ((@((Call 'GET' $acc $tokenT).body.data.items) | Where-Object userId -eq "$student1")[0].editable) 'True' 'setter can edit'
    Expect (Call 'PUT' "$acc2/$student1" $tokenA @{ extraTimePercent = 25 }).body.data.changed 'True' 'admin overrides'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 0 }).status 403 'original teacher locked after admin change'
    Expect (Call 'PUT' "$acc/$student1" $tokenA @{ extraTimePercent = 0 }).body.data.extraTimePercent 0 'admin clears'
    # Mức 0 → giáo viên nào của lớp cũng đặt được; giáo viên gốc đặt lại 50 (và giữ quyền đổi cho các bước sau)
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 50 }).body.data.extraTimePercent 50 'teacher sets 50 again'
    Sql "DELETE dbo.ClassUsers WHERE ClassId=$class2; DELETE dbo.Classes WHERE Id=$class2;" | Out-Null
    $mine = @((Call 'GET' '/web/student/schedules' $tokenS1).body.data | Where-Object id -eq $sLate)[0]
    Expect "$($mine.durationMinutes)|$($mine.extraTimePercent)|$($mine.extraMinutes)" '30|50|15' 'student sees +15 minutes'
    $mine0 = @((Call 'GET' '/web/student/schedules' $tokenS0).body.data | Where-Object id -eq $sLate)[0]
    Expect "$($mine0.extraTimePercent)|$($mine0.extraMinutes)" '0|0' 'no accommodation'
    Pass '403/404 quyền; 400 mức lạ; 404 ngoài lớp; đặt 50 % (audit, idempotent); học viên thấy +15 phút'

    Write-Output '== Mô tả ảnh (Q26-9)'
    $up = Call 'POST' '/web/media' $tokenA $null $null @{ file = Get-Item $png }
    Expect $up.status 201 'upload'
    $mediaId = [Guid]$up.body.data.id
    $base = "/web/questions/$freeQ/media"
    Expect (Call 'POST' $base $tokenA @{ mediaId = $mediaId }).body.message 'MEDIA_ALT_REQUIRED' 'image without alt'
    Expect (Call 'POST' $base $tokenA @{ mediaId = $mediaId; altText = '   ' }).body.message 'MEDIA_ALT_REQUIRED' 'blank alt'
    Expect (Call 'POST' $base $tokenA @{ mediaId = $mediaId; altText = ('x' * 251) }).body.message 'MEDIA_ALT_TOO_LONG' 'alt too long'
    $att = Call 'POST' $base $tokenA @{ mediaId = $mediaId; altText = '  Biểu đồ cột doanh thu  ' }
    Expect "$($att.status)|$(@($att.body.data.items)[0].altText)|$(@($att.body.data.items)[0].missingAlt)" '200|Biểu đồ cột doanh thu|False' 'attach with alt (trimmed)'
    Expect (Call 'PUT' "$base/$mediaId" $tokenA @{ altText = '' }).body.message 'MEDIA_ALT_REQUIRED' 'cannot clear image alt'
    Expect (@((Call 'PUT' "$base/$mediaId" $tokenA @{ altText = 'Biểu đồ cột 2025' }).body.data.items)[0].altText) 'Biểu đồ cột 2025' 'update alt'
    Expect (Call 'PUT' "$base/$mediaId" $tokenS0 @{ altText = 'x' }).status 403 'student cannot edit alt'
    # Câu đã vào đề (khóa): ảnh cũ không có mô tả → nhãn; vẫn sửa mô tả được
    Sql "INSERT dbo.QuestionMedia(QuestionId,MediaId,SortOrder) VALUES ($examQ,'$mediaId',1);" | Out-Null
    Expect (Call 'GET' "/web/questions/$examQ" $tokenA).body.data.missingAltCount 1 'missing alt label'
    Expect (Call 'POST' "/web/questions/$examQ/media" $tokenA @{ mediaId = $mediaId; altText = 'x' }).body.message 'QUESTION_LOCKED' 'locked attach'
    $fix = Call 'PUT' "/web/questions/$examQ/media/$mediaId" $tokenA @{ altText = 'Sơ đồ mạch điện' }
    Expect "$($fix.status)|$($fix.body.data.locked)" '200|True' 'alt editable on locked question'
    Expect (Call 'GET' "/web/questions/$examQ" $tokenA).body.data.missingAltCount 0 'label cleared'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$admin' AND Action=N'question.media.alt';") 2 'alt audit'
    Pass 'ảnh bắt buộc mô tả (trim, ≤ 250); sửa mô tả (kể cả câu khóa); nhãn thiếu mô tả; audit'

    Write-Output '== Hạn nộp có gia hạn (Q26-3/4)'
    $st1 = Call 'POST' "/web/exam-schedules/$sLate/attempts" $tokenS1 @{ noticeAcknowledged = $true }
    $st0 = Call 'POST' "/web/exam-schedules/$sLate/attempts" $tokenS0 @{ noticeAcknowledged = $true }
    Expect "$($st1.status)|$($st0.status)" '200|200' 'start'
    $a1 = [Guid]$st1.body.data.attemptId; $a0 = [Guid]$st0.body.data.attemptId; $k1 = $st1.body.data.sessionKey; $k0 = $st0.body.data.sessionKey
    Expect "$($st1.body.data.extraTimePercent)|$($st0.body.data.extraTimePercent)" '50|0' 'percent captured'
    $o1 = OverEnd $a1; $o0 = OverEnd $a0
    if ($o1 -lt 899 -or $o1 -gt 901) { throw "S1 deadline should be schedule end + 15 min, got $o1 s" }
    Expect $o0 0 'S0 deadline = schedule end'
    Expect (@($st1.body.data.questions)[0].media[0].alt) 'Sơ đồ mạch điện' 'snapshot carries alt'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 0 }).status 200 'profile changed after start'
    $again = Call 'GET' "/web/attempts/$a1" $tokenS1 $null $k1
    Expect "$($again.body.data.extraTimePercent)|$((OverEnd $a1) -ge 899)" '50|True' 'running attempt keeps captured level'
    Pass 'vào muộn: S1 (+50 %) quá giờ đóng lịch đúng 15 phút, S0 chặn ở giờ đóng; mức chụp vào lượt; snapshot có alt'

    Write-Output '== Cộng giờ khi có sự cố (Q26-5)'
    $ext = "/web/integrity/attempts/$a0/extend"
    Expect (Call 'POST' $ext $tokenS0 @{ minutes = 10; reason = 'x' }).status 403 'student cannot extend'
    Expect (Call 'POST' $ext $tokenT2 @{ minutes = 10; reason = 'x' }).status 404 'other teacher'
    Expect (Call 'POST' $ext $tokenT @{ minutes = 10 }).body.message 'REASON_REQUIRED' 'reason required'
    Expect (Call 'POST' $ext $tokenT @{ minutes = 0; reason = 'x' }).body.message 'INVALID_EXTEND_MINUTES' '0 minutes'
    Expect (Call 'POST' $ext $tokenT @{ minutes = 61; reason = 'x' }).body.message 'INVALID_EXTEND_MINUTES' '61 minutes'
    $e1 = Call 'POST' $ext $tokenT @{ minutes = 10; reason = 'Mat dien phong 3' }
    Expect "$($e1.status)|$($e1.body.data.extraMinutesGranted)|$(OverEnd $a0)" '200|10|600' 'extend 10'
    Expect (Call 'POST' $ext $tokenA @{ minutes = 60; reason = 'Hong may' }).body.data.extraMinutesGranted 70 'admin extend 60'
    $lim = Call 'POST' $ext $tokenT @{ minutes = 60; reason = 'lai' }
    Expect "$($lim.status)|$($lim.body.message)|$($lim.body.data.grantedMinutes)|$($lim.body.data.maxMinutes)" '409|EXTEND_LIMIT_REACHED|70|120' 'total ≤ 120'
    Expect (Sql "SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$a0' AND Kind=N'timeExtended' AND ActorUserId IS NOT NULL;") 2 'timeExtended events'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE Action=N'attempt.extend' AND EntityId=N'$a0';") 2 'extend audit'
    $ie = Call 'POST' "/web/attempts/$a0/integrity-events" $tokenS0 @{ events = @() } $k0
    Expect "$($ie.status)|$($ie.body.data.extraMinutesGranted)|$([DateTime]$ie.body.data.deadline -gt (Get-Date).ToUniversalTime().AddMinutes(75))" '200|70|True' 'integrity-events returns new deadline'
    $tl = (Call 'GET' "/web/integrity/attempts/$a0" $tokenT).body.data
    Expect "$($tl.attempt.extraMinutesGranted)|$($tl.attempt.maxExtraMinutes)|$($tl.summary.flags.Count)" '70|120|0' 'timeline fields, no flag'
    $row = @((Call 'GET' "/web/teacher/classes/$class/integrity" $tokenT).body.data.items | Where-Object attemptId -eq "$a1")[0]
    Expect "$($row.extraTimePercent)|$($row.extraMinutesGranted)" '50|0' 'class integrity list shows accommodation'
    Pass '403/404 quyền; lý do bắt buộc; 1–60 phút; tổng ≤ 120 (409); sự kiện + audit; đồng hồ nhận hạn mới qua integrity-events'

    Write-Output '== Xem lại chờ lượt được gia hạn (Q26-3)'
    Expect (Call 'POST' "/web/attempts/$a0/submit" $tokenS0 @{ revision = $st0.body.data.revision } $k0).status 200 'S0 submit'
    Expect (Call 'POST' "/web/integrity/attempts/$a0/extend" $tokenT @{ minutes = 5; reason = 'x' }).body.message 'ATTEMPT_CLOSED' 'extend after submit'
    # Lịch đóng 1 phút trước; S1 còn hạn (được gia hạn) → chưa mở xem lại cho S0
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLate;
         UPDATE dbo.ExamAttempts SET DeadlineUtc=DATEADD(minute,14,SYSUTCDATETIME()) WHERE Id='$a1';" | Out-Null
    Expect (Call 'GET' "/web/attempts/$a0/review" $tokenS0).body.message 'REVIEW_NOT_RELEASED' 'review waits for extended attempt'
    $m0 = @((Call 'GET' '/web/attempts/mine' $tokenS0).body.data.items | Where-Object attemptId -eq "$a0")[0]
    Expect $m0.reviewAvailable 'False' 'mine reviewAvailable false'
    $sch1 = @((Call 'GET' '/web/student/schedules' $tokenS1).body.data | Where-Object id -eq $sLate)[0]
    Expect "$($sch1.scheduleState)|$($sch1.latestAttemptState)" 'open|inProgress' 'extended student still sees open'
    $sv = Call 'PUT' "/web/attempts/$a1/answers" $tokenS1 (Answer $st1.body.data) $k1
    Expect $sv.status 200 'S1 saves after schedule end'
    Expect (Call 'POST' "/web/attempts/$a1/submit" $tokenS1 @{ revision = $sv.body.data.revision } $k1).status 200 'S1 submit'
    Expect (Call 'GET' "/web/attempts/$a0/review" $tokenS0).status 200 'review opens after last extended attempt'
    Pass 'xem lại/reviewAvailable chờ lượt gia hạn; học viên gia hạn vẫn "open", lưu được sau giờ đóng; nộp xong mới mở xem lại'

    Write-Output '== Thi thử nhân thời lượng (Q26-7)'
    Expect (Call 'PUT' "$acc/$student1" $tokenT @{ extraTimePercent = 100 }).status 200 'set 100'
    $mock = Call 'POST' '/web/student/practice' $tokenS1 @{ subjectId = $subject; questionCount = 1; revealMode = 'end'; kind = 'mock'; durationMinutes = 10 }
    Expect "$($mock.status)|$($mock.body.data.extraTimePercent)|$($mock.body.data.durationMinutes)" '201|100|10' 'mock created'
    $span = [int](Sql "SELECT DATEDIFF(second,CreatedAtUtc,DeadlineUtc) FROM dbo.PracticeSessions WHERE Id='$($mock.body.data.id)';")
    Expect $span 1200 'mock 10 min × 2 = 20 min'
    $plain = Call 'POST' '/web/student/practice' $tokenS0 @{ subjectId = $subject; questionCount = 1; revealMode = 'end'; kind = 'mock'; durationMinutes = 10 }
    Expect "$($plain.body.data.extraTimePercent)|$([int](Sql "SELECT DATEDIFF(second,CreatedAtUtc,DeadlineUtc) FROM dbo.PracticeSessions WHERE Id='$($plain.body.data.id)';"))" '0|600' 'no accommodation mock'
    Pass 'thi thử +100 % → 20 phút; không gia hạn giữ 10 phút'
    Write-Output "TOBE_T26_ACCOMMODATION_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $student1, $teacher, $teacher2, $admin) | ForEach-Object { "'$_'" }) -join ','
    Clean "DELETE dbo.MediaReferences WHERE SourceId IN (SELECT Id FROM dbo.PracticeSessions WHERE UserId IN ($users));
      DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users);
      DELETE dbo.ReviewCardSources WHERE UserId IN ($users); DELETE dbo.ReviewCards WHERE UserId IN ($users);
      DELETE dbo.PracticeSessions WHERE UserId IN ($users); DELETE dbo.StudentAccommodations WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.AttemptIntegrityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.MediaReferences WHERE SourceId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    Clean "DELETE dbo.ClassUsers WHERE ClassId IN (SELECT Id FROM dbo.Classes WHERE ClassCode=N'T26o-$tag'); DELETE dbo.Classes WHERE ClassCode=N'T26o-$tag';"
    if ($subject -gt 0) { Clean "DELETE qm FROM dbo.QuestionMedia qm JOIN dbo.Questions q ON q.Id=qm.QuestionId WHERE q.SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    if ($mediaId) {
        Clean "DELETE dbo.MediaReferences WHERE MediaId='$mediaId'; DELETE dbo.MediaFiles WHERE Id='$mediaId';"
        $n = "$mediaId".Replace('-', '').ToLowerInvariant(); Remove-Item -LiteralPath (Join-Path (Join-Path $mediaRoot $n.Substring(0, 2)) $n) -ErrorAction SilentlyContinue
    }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't26seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
