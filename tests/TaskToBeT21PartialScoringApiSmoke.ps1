# To-be T21 - Cham tung phan (THPT 2025) + thoi gian lam tung cau: cach cham cua de (snapshot v8), diem bai thi, outcome,
# xem lai, luyen tap (kiem tra tung cau, diem), khoa doi cach cham khi da co luot, kep thoi gian.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development) trỏ vào DB bản sao đã áp migration T21. Chỉ ghi bản sao; dọn trong finally.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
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
function Call([string]$method, [string]$url, [string]$token = '', $json = $null) {
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true; Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $json) { $p.ContentType = 'application/json; charset=utf-8'; $p.Body = [Text.Encoding]::UTF8.GetBytes(($json | ConvertTo-Json -Compress -Depth 8)) }
    $r = Invoke-WebRequest @p
    $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    return @{ status = [int]$r.StatusCode; body = if ($text) { $text | ConvertFrom-Json } else { $null } }
}
function Expect($actual, $expected, [string]$case) { if ("$actual" -cne "$expected") { throw "$case expected '$expected', got '$actual'" } }
function Pass([string]$case) { Write-Output "  PASS $case" }
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T21 $name',N't21$name$tag',N't21$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t21$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }

$seed = [Guid]::Empty; $examiner = [Guid]::NewGuid(); $mail = $null; $subject = 0
try {
    $email = "t21seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T21 SV'; userName = "t21seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $examinerEmail = CloneUser $examiner 2 'examiner' $seed
    Sql "INSERT dbo.UserPermissions(UserId,PermissionId) VALUES ('$examiner',1),('$examiner',2);" | Out-Null
    $tokenE = LoginToken $examinerEmail

    # Môn: câu 4 mệnh đề (Đ, S, Đ, S) + câu một đáp án; đề chấm từng phần (2 câu × 1 điểm), lịch đang mở cho lớp của học viên
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$examiner';
INSERT dbo.Subjects(Name,Status) VALUES (N'T21 môn $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T21 mệnh đề $tag',SYSUTCDATETIME(),1,@s,6,1); DECLARE @q6 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q6,N'Ý 1',1,1),(@q6,N'Ý 2',0,1),(@q6,N'Ý 3',1,1),(@q6,N'Ý 4',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T21 một đáp án $tag',SYSUTCDATETIME(),1,@s,2,1); DECLARE @q2 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q2,N'OK',1,1),(@q2,N'NO',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult,ScoringPolicy)
VALUES (N'T21 đề $tag',@s,2,1,1,2,1,30,1,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES (@e,N'T21',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (@v,@q6,1),(@v,@q2,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES (N'T21 $tag',N'T21-$tag',5,@user,@s,1); DECLARE @c int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@c,'$seed',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES (@e,N'T21 lịch',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
DECLARE @sc int=SCOPE_IDENTITY();
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) VALUES (@c,@sc);
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@sc);
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $schedule = [int]$p[2]

    Write-Output '== Cấu hình cách chấm của đề'
    $examBody = @{ name = "T21 đề API $tag"; subjectId = $subject; numberOfQuestions = 2; numberOfRepeat = 1; allowViewResult = $true; maximmumMark = 2; passMark = 1; duration = 30; status = 2 }
    Expect (Call 'POST' '/web/exams' $tokenE ($examBody + @{ scoringPolicy = 2 })).status 400 'scoringPolicy 2 rejected'
    $created = Call 'POST' '/web/exams' $tokenE ($examBody + @{ scoringPolicy = 1 })
    if ($created.status -notin 200, 201) { throw "create exam $($created.status)" }
    $createdId = [int]$created.body.data.id
    Expect (Call 'GET' "/web/exams/$createdId" $tokenE).body.data.scoringPolicy 1 'policy saved'
    Expect (Call 'PUT' "/web/exams/$createdId" $tokenE ($examBody + @{ scoringPolicy = 0 })).body.data.scoringPolicy 0 'policy changeable before attempts'
    # Review T21 N5: PUT không gửi scoringPolicy → giữ nguyên (không âm thầm về chấm cả câu)
    Expect (Call 'PUT' "/web/exams/$createdId" $tokenE ($examBody + @{ scoringPolicy = 1 })).body.data.scoringPolicy 1 'set partial'
    Expect (Call 'PUT' "/web/exams/$createdId" $tokenE $examBody).body.data.scoringPolicy 1 'omitted policy kept'
    Pass 'giá trị ngoài 0/1 → 400; lưu và đổi được khi chưa có lượt làm bài'

    Write-Output '== Bài thi chấm từng phần: 3/4 ý đúng = 0,5 điểm; thời gian làm câu'
    $start = Call 'POST' "/web/exam-schedules/$schedule/attempts" $tokenS
    Expect $start.status 200 'start'
    $attempt = $start.body.data.attemptId
    Expect (Sql "SELECT CONCAT(JSON_VALUE(SnapshotJson,'$.version'),'|',JSON_VALUE(SnapshotJson,'$.scoringPolicy')) FROM dbo.ExamAttempts WHERE Id='$attempt';") '9|partial' 'snapshot v9 + policy'
    $qs = @($start.body.data.questions); $st = @($qs | Where-Object questionTypeId -eq 6)[0]; $one = @($qs | Where-Object questionTypeId -eq 2)[0]
    $truth = @{}; foreach ($kv in (Sql "SELECT STRING_AGG(CONCAT(JSON_VALUE(o.value,'$.id'),'=',JSON_VALUE(o.value,'$.isCorrect')),',') FROM dbo.ExamAttempts a CROSS APPLY OPENJSON(a.SnapshotJson,'$.questions') q CROSS APPLY OPENJSON(q.value,'$.options') o WHERE a.Id='$attempt' AND JSON_VALUE(q.value,'$.questionTypeId')='6';") -split ',') { $x = $kv.Split('='); $truth[$x[0].ToLowerInvariant()] = $x[1] -eq 'true' }
    # 3 ý đúng, ý cuối sai
    $items = @(0..3 | ForEach-Object { $o = $st.options[$_]; $v = $truth[([string]$o.id).ToLowerInvariant()]; @{ optionId = $o.id; value = $(if ($_ -lt 3) { $v } else { -not $v }) } })
    $ok = @($one.options | Where-Object content -eq 'OK')[0].id
    $rev = $start.body.data.revision
    Expect (Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $rev; answers = @(@{ questionId = $one.id; selectedAnswerIds = @($ok); timeMs = -1 }) }).status 400 'negative timeMs → 400'
    # Số liệu vô lý (lớn hơn thời gian thực đã trôi) → kẹp: tổng các câu ≤ thời gian từ lúc bắt đầu + 5 giây
    $bogus = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $rev; answers = @(
        @{ questionId = $st.id; selectedAnswerIds = @(); items = $items; timeMs = 1000 },
        @{ questionId = $one.id; selectedAnswerIds = @($ok); timeMs = 999999999 }) }
    Expect $bogus.status 200 'save with bogus time'
    $sum = (@($bogus.body.data.savedAnswers) | ForEach-Object { [long]$_.timeMs } | Measure-Object -Sum).Sum
    if ($sum -gt 120000 -or $sum -lt 1) { throw "time not clamped to elapsed: sum=$sum" }
    # Số liệu hợp lý → giữ nguyên
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $bogus.body.data.revision; answers = @(
        @{ questionId = $st.id; selectedAnswerIds = @(); items = $items; timeMs = 1500 },
        @{ questionId = $one.id; selectedAnswerIds = @($ok); timeMs = 700 }) }
    Expect "$(@(@($save.body.data.savedAnswers) | Where-Object questionId -eq $st.id)[0].timeMs)|$(@(@($save.body.data.savedAnswers) | Where-Object questionId -eq $one.id)[0].timeMs)" '1500|700' 'plausible times kept'
    # Lưu lần nữa không gửi timeMs → giữ giá trị cũ
    $save2 = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $save.body.data.revision; answers = @(
        @{ questionId = $st.id; selectedAnswerIds = @(); items = $items }, @{ questionId = $one.id; selectedAnswerIds = @($ok) }) }
    Expect @(@($save2.body.data.savedAnswers) | Where-Object questionId -eq $st.id)[0].timeMs 1500 'missing timeMs keeps previous'
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save2.body.data.revision }).status 200 'submit'
    Expect (Sql "SELECT CONCAT(CAST(TotalMark AS decimal(5,2)),'|',IsPassed) FROM dbo.ExamAttemptSubmissions WHERE ExamAttemptId='$attempt';") '1.50|1' 'total 0,5 + 1 = 1,5 (pass 1)'
    Expect (Sql "SELECT STRING_AGG(CONCAT(CAST(ScoreFraction AS decimal(5,2)),':',IsCorrect,':',CASE WHEN TimeOnQuestionMs IS NULL THEN 'null' ELSE 'ok' END),',') WITHIN GROUP (ORDER BY ScoreFraction) FROM dbo.QuestionOutcomes WHERE SourceId='$attempt';") '0.50:0:ok,1.00:1:ok' 'outcomes fraction + IsCorrect + time'
    Pass 'snapshot v8 partial; 3/4 ý = 0,5; tổng 1,5; IsCorrect = đúng hoàn toàn; thời gian âm 400, kẹp, giữ khi không gửi'

    Write-Output '== Khóa đổi cách chấm khi đã có lượt; xem lại có điểm từng câu'
    $locked = Call 'PUT' "/web/exams/$exam" $tokenE @{ name = "T21 đề $tag"; subjectId = $subject; numberOfQuestions = 2; numberOfRepeat = 1; allowViewResult = $true; maximmumMark = 2; passMark = 1; duration = 30; status = 1; scoringPolicy = 0 }
    Expect $locked.status 409 'policy locked after attempts'
    Sql "UPDATE dbo.ExamSchedules SET StartTime=DATEADD(hour,-2,SYSUTCDATETIME()), EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$schedule;" | Out-Null
    $review = Call 'GET' "/web/attempts/$attempt/review" $tokenS
    Expect $review.status 200 'review'
    Expect $review.body.data.scoringPolicy 'partial' 'review policy'
    $rq = @($review.body.data.questions | Where-Object id -eq $st.id)[0]
    Expect "$($rq.isCorrect)|$($rq.scoreFraction)|$($rq.earnedPoints)|$($rq.point)|$($rq.timeMs)" 'False|0.5|0.5|1|1500' 'review partial question'
    Pass 'PUT đổi cách chấm → 409; review có scoreFraction, earnedPoints, point, timeMs'

    Write-Output '== Luyện tập luôn chấm từng phần'
    $pr = Call 'POST' '/web/student/practice' $tokenS @{ subjectId = $subject; questionCount = 2; revealMode = 'perQuestion'; kind = 'practice' }
    Expect $pr.status 201 'create practice'
    $prId = $pr.body.data.id; $pq = @($pr.body.data.questions); $pst = @($pq | Where-Object questionTypeId -eq 6)[0]; $pone = @($pq | Where-Object questionTypeId -eq 2)[0]
    Expect (Sql "SELECT JSON_VALUE(SnapshotJson,'$.scoringPolicy') FROM dbo.PracticeSessions WHERE Id='$prId';") 'partial' 'practice snapshot partial'
    $ptruth = @{}; foreach ($kv in (Sql "SELECT STRING_AGG(CONCAT(JSON_VALUE(o.value,'$.id'),'=',JSON_VALUE(o.value,'$.isCorrect')),',') FROM dbo.PracticeSessions a CROSS APPLY OPENJSON(a.SnapshotJson,'$.questions') q CROSS APPLY OPENJSON(q.value,'$.options') o WHERE a.Id='$prId' AND JSON_VALUE(q.value,'$.questionTypeId')='6';") -split ',') { $x = $kv.Split('='); $ptruth[$x[0].ToLowerInvariant()] = $x[1] -eq 'true' }
    $pitems = @(0..3 | ForEach-Object { $o = $pst.options[$_]; $v = $ptruth[([string]$o.id).ToLowerInvariant()]; @{ optionId = $o.id; value = $(if ($_ -lt 2) { $v } else { -not $v }) } })
    $check = Call 'POST' "/web/student/practice/$prId/questions/$($pst.id)/check" $tokenS @{ revision = 0; selectedAnswerIds = @(); items = $pitems }
    Expect "$($check.status)|$($check.body.data.result.isCorrect)|$($check.body.data.result.scoreFraction)" '200|False|0.25' 'check 2/4 → 0,25'
    $pok = @($pone.options | Where-Object content -eq 'OK')[0].id
    $psave = Call 'PUT' "/web/student/practice/$prId/answers" $tokenS @{ revision = $check.body.data.revision; answers = @(
        @{ questionId = $pst.id; selectedAnswerIds = @(); items = $pitems; timeMs = 3000 }, @{ questionId = $pone.id; selectedAnswerIds = @($pok); timeMs = 2000 }) }
    Expect $psave.status 200 'practice save (checked question keeps answer, gets time)'
    Expect @(@($psave.body.data.answers) | Where-Object questionId -eq $pst.id)[0].timeMs 3000 'checked question time'
    Expect (Call 'POST' "/web/student/practice/$prId/finish" $tokenS @{ revision = $psave.body.data.revision }).status 200 'finish practice'
    $prow = (Call 'GET' "/web/student/practice/$prId/review" $tokenS).body.data
    Expect "$($prow.correctCount)|$($prow.score)" '1|1.25' 'correctCount = fully correct, score = 0,25 + 1'
    Expect "$(@($prow.questions | Where-Object id -eq $pst.id)[0].scoreFraction)|$(@($prow.questions | Where-Object id -eq $pst.id)[0].timeMs)" '0.25|3000' 'practice review fraction + time'
    $mine = @((Call 'GET' '/web/student/practice/mine?page=1&pageSize=10' $tokenS).body.data.items | Where-Object id -eq $prId)[0]
    Expect "$($mine.correctCount)|$($mine.score)" '1|1.25' 'history score'
    Pass 'snapshot luyện tập partial; kiểm tra 2/4 → 0,25; câu đã chốt nhận thời gian; correctCount 1, score 1,25'
    Write-Output "TOBE_T21_PARTIAL_SCORING_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = "SELECT Id FROM dbo.Users WHERE Email IN (N't21seed$tag@example.invalid') OR Id='$examiner'"
    $exams = "SELECT Id FROM dbo.Exams WHERE SubjectId IN (SELECT Id FROM dbo.Subjects WHERE Name=N'T21 môn $tag')"
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);"
    Clean "DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId IN ($exams));
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId IN ($exams)); DELETE dbo.ExamAttempts WHERE ExamId IN ($exams);
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId IN ($exams)); DELETE dbo.ExamSchedules WHERE ExamId IN ($exams);
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId IN ($exams)); DELETE dbo.ExamDetails WHERE ExamId IN ($exams);
      DELETE dbo.Exams WHERE Id IN ($exams);"
    Clean "DELETE dbo.ClassUsers WHERE ClassId IN (SELECT Id FROM dbo.Classes WHERE ClassCode=N'T21-$tag'); DELETE dbo.Classes WHERE ClassCode=N'T21-$tag';
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId IN (SELECT Id FROM dbo.Subjects WHERE Name=N'T21 môn $tag');
      DELETE dbo.Questions WHERE SubjectId IN (SELECT Id FROM dbo.Subjects WHERE Name=N'T21 môn $tag'); DELETE dbo.Subjects WHERE Name=N'T21 môn $tag';"
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users);"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
