param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T24 — runner smoke trình duyệt "hiểu sai theo phương án": tạo học viên (đăng ký thật) + admin + giảng viên, môn có
# q1/q2 (một đáp án OK/D1/D2/D3) trong đề, lớp 3 học viên; qua API: tạo 2 hiểu sai, gắn q1.D1/q2.D1 → A, q1.D2 → B; học viên
# làm bài thật (q1 chọn D1) rồi lịch kết thúc; 2 học viên khác có lượt sA (SQL). Chạy ../DACN_FE/tests/misconceptionBrowserSmoke.mjs;
# kiểm DB (tạo nhanh + gắn q1.D3, lý do sổ lỗi = misconception, phiên luyện theo hiểu sai); dọn theo tag.
# Cần API ở $BaseUrl và Vite https://localhost:5173.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/misconceptionBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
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
function Call([string]$method, [string]$url, [string]$token, $json = $null) {
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true; Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $json) { $p.ContentType = 'application/json; charset=utf-8'; $p.Body = [Text.Encoding]::UTF8.GetBytes(($json | ConvertTo-Json -Compress -Depth 8)) }
    $r = Invoke-WebRequest @p
    $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    return @{ status = [int]$r.StatusCode; body = if ($text) { $text | ConvertFrom-Json } else { $null } }
}
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T24FE $name',N't24fe$name$tag',N't24fe$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t24fe$name$tag@example.invalid"
}
$email = "t24feseed$tag@example.invalid"
$seed = [Guid]::Empty; $admin = [Guid]::NewGuid(); $teacher = [Guid]::NewGuid(); $s1 = [Guid]::NewGuid(); $s2 = [Guid]::NewGuid()
$mail = $null; $subject = 0; $exam = 0; $class = 0
try {
    $r = Auth 'register' @{ fullName = 'T24FE seed'; userName = "t24feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $adminEmail = CloneUser $admin 1 'admin' $seed
    $teacherEmail = CloneUser $teacher 3 'teacher' $seed
    CloneUser $s1 4 's1' $seed | Out-Null; CloneUser $s2 4 's2' $seed | Out-Null
    $tokenA = [string](Auth 'login' @{ keyword = $adminEmail; password = $password }).body.data.accessToken

    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$admin';
INSERT dbo.Subjects(Name,Status) VALUES (N'T24 FE mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T24 FE C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
DECLARE @QT TABLE(N int, QId int, OkId int, D1Id int, D2Id int, D3Id int);
DECLARE @n int=1, @q int;
WHILE @n <= 2 BEGIN
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId)
  VALUES (CONCAT(N'T24 FE $tag cau q',@n),SYSUTCDATETIME(),1,@s,2,@c1,1);
  SET @q=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK-$tag',1,1);
  INSERT @QT(N,QId,OkId) VALUES (@n,@q,SCOPE_IDENTITY());
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D1-$tag',0,1); UPDATE @QT SET D1Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D2-$tag',0,1); UPDATE @QT SET D2Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D3-$tag',0,1); UPDATE @QT SET D3Id=SCOPE_IDENTITY() WHERE N=@n;
  SET @n+=1;
END
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T24 FE de $tag',@s,2,3,1,2,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T24FE',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) SELECT @v,QId,1 FROM @QT;
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T24 FE $tag',N'T24FE-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1),(@class,'$s1',1),(@class,'$s2',1);
DECLARE @past datetime2=DATEADD(hour,-3,SYSUTCDATETIME());
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES (@e,N'T24FE sA',@past,DATEADD(hour,-1,SYSUTCDATETIME()),1,1),
  (@e,N'T24FE sLive',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e;
DECLARE @sA int=(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T24FE sA');
DECLARE @snap nvarchar(max)=(SELECT 8 AS version, (SELECT 1 AS point, q.QId AS sourceQuestionId, 2 AS questionTypeId,
  (SELECT x.Id AS sourceAnswerId, CAST(x.Ok AS bit) AS isCorrect FROM (VALUES (q.OkId,1),(q.D1Id,0),(q.D2Id,0),(q.D3Id,0)) x(Id,Ok) FOR JSON PATH) AS options
  FROM @QT q ORDER BY q.N FOR JSON PATH) AS questions FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @A TABLE(K nvarchar(4), U uniqueidentifier, Id uniqueidentifier DEFAULT NEWID());
INSERT @A(K,U) VALUES ('A1','$s1'),('A2','$s2');
INSERT dbo.ExamAttempts(Id,UserId,ExamScheduleId,ExamId,ExamDetailId,StartedAtUtc,DeadlineUtc,FinishedAtUtc,State,Revision,SnapshotJson,DraftJson,PassMark,AllowViewResult)
SELECT Id,U,@sA,@e,@v,@past,DATEADD(minute,30,@past),DATEADD(minute,20,@past),N'submitted',0,@snap,N'[]',1,1 FROM @A;
INSERT dbo.ExamAttemptSubmissions(ExamAttemptId,SubmittedAtUtc,TimeTakenSeconds,TotalMark,IsPassed,AnswersJson)
SELECT Id,DATEADD(minute,20,@past),60,1,1,N'[]' FROM @A;
-- s1: q1 chọn D1 (hiểu sai A), q2 đúng; s2: q1 chọn D2 (hiểu sai B), q2 đúng
DECLARE @O TABLE(K nvarchar(4), N int, Pick nvarchar(3));
INSERT @O VALUES ('A1',1,'d1'),('A1',2,'ok'),('A2',1,'d2'),('A2',2,'ok');
INSERT dbo.QuestionOutcomes(SourceKind,SourceId,SnapshotQuestionId,UserId,SubjectId,ExamScheduleId,SourceQuestionId,ChapterId,TagIdsJson,IsCorrect,ScoreFraction,IsAnswered,SelectedAnswerIdsJson,FinishedAtUtc,ClassificationSource)
SELECT N'exam',a.Id,NEWID(),a.U,@s,@sA,q.QId,@c1,N'[]',CASE WHEN o.Pick='ok' THEN 1 ELSE 0 END,CASE WHEN o.Pick='ok' THEN 1 ELSE 0 END,1,
  CONCAT('[',CASE o.Pick WHEN 'ok' THEN q.OkId WHEN 'd1' THEN q.D1Id ELSE q.D2Id END,']'),DATEADD(minute,20,@past),N'snapshot'
FROM @O o JOIN @A a ON a.K=o.K JOIN @QT q ON q.N=o.N;
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@c1,'|',(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T24FE sLive'),'|',
  (SELECT CONCAT(QId,',',D1Id,',',D2Id,',',D3Id) FROM @QT WHERE N=1),'|',(SELECT CONCAT(QId,',',D1Id) FROM @QT WHERE N=2));
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $chapter = [int]$p[3]; $sLive = [int]$p[4]
    $a1 = $p[5].Split(',') | ForEach-Object { [int]$_ }; $a2 = $p[6].Split(',') | ForEach-Object { [int]$_ }
    $q1 = $a1[0]; $q2 = $a2[0]

    # Hiểu sai + liên kết qua API (admin)
    $m1 = Call 'POST' '/web/misconceptions' $tokenA @{ subjectId = $subject; chapterId = $chapter; name = "Hieu sai A $tag"; description = "Cach sua A $tag" }
    if ($m1.status -ne 201) { throw "create M1 $($m1.status)" }
    $m2 = Call 'POST' '/web/misconceptions' $tokenA @{ subjectId = $subject; name = "Hieu sai B $tag" }
    Expect (Call 'PUT' "/web/questions/$q1/answer-misconceptions" $tokenA @{ links = @(@{ answerId = $a1[1]; misconceptionId = $m1.body.data.id }, @{ answerId = $a1[2]; misconceptionId = $m2.body.data.id }) }).status 200 'link q1'
    Expect (Call 'PUT' "/web/questions/$q2/answer-misconceptions" $tokenA @{ links = @(@{ answerId = $a2[1]; misconceptionId = $m1.body.data.id }) }).status 200 'link q2'

    # Học viên làm bài thật: q1 chọn D1, q2 đúng; rồi lịch kết thúc
    $start = Call 'POST' "/web/exam-schedules/$sLive/attempts" $tokenS
    Expect $start.status 200 'start'
    $attempt = [string]$start.body.data.attemptId
    $answers = @(@($start.body.data.questions) | ForEach-Object {
        $pick = if ($_.content -like '*q1') { "D1-$tag" } else { "OK-$tag" }
        @{ questionId = $_.id; selectedAnswerIds = @(@($_.options | Where-Object content -eq $pick)[0].id) } })
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $start.body.data.revision; answers = $answers }
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save.body.data.revision }).status 200 'submit'
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLive;" | Out-Null

    $env:DACN_QA_ADMIN_EMAIL = $adminEmail; $env:DACN_QA_TEACHER_EMAIL = $teacherEmail; $env:DACN_QA_STUDENT_EMAIL = $email
    $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag; $env:DACN_QA_DATABASE = $Database
    $env:DACN_QA_Q1 = "$q1"; $env:DACN_QA_ATTEMPT = $attempt
    Push-Location ../DACN_FE
    try { & node tests/misconceptionBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T24 misconception browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_ADMIN_EMAIL, Env:DACN_QA_TEACHER_EMAIL, Env:DACN_QA_STUDENT_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG,
            Env:DACN_QA_DATABASE, Env:DACN_QA_Q1, Env:DACN_QA_ATTEMPT -ErrorAction SilentlyContinue
    }
    Expect (Sql "SELECT m.Name FROM dbo.AnswerMisconceptions am JOIN dbo.Misconceptions m ON m.Id=am.MisconceptionId WHERE am.AnswerId=$($a1[3]);") "Hieu sai FE $tag" 'quick-created misconception linked to q1.D3'
    Expect (Sql "SELECT ReasonCode FROM dbo.ReviewCards WHERE UserId='$seed' AND SourceQuestionId=$q1;") 'misconception' 'notebook reason saved from suggestion'
    Expect (Sql "SELECT COUNT(*) FROM dbo.PracticeSessions WHERE UserId='$seed' AND JSON_VALUE(CriteriaJson,'$.misconceptionId')='$($m1.body.data.id)';") '1' 'practice from misconception'
    Write-Output "TOBE_T24_MISCONCEPTION_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $admin, $teacher, $s1, $s2) | ForEach-Object { "'$_'" }) -join ','
    # T28: trang xem lại ghi AiTutorEvents ("shown") — xóa trước câu/người dùng (khóa ngoại)
    Clean "DELETE te FROM dbo.AiTutorEvents te JOIN dbo.Questions q ON q.Id=te.QuestionId WHERE q.SubjectId=$subject; DELETE dbo.AiTutorEvents WHERE UserId IN ($users);"
    Clean "DELETE dbo.ReviewCardSources WHERE UserId IN ($users); DELETE dbo.ReviewCards WHERE UserId IN ($users);
      DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE am FROM dbo.AnswerMisconceptions am JOIN dbo.Misconceptions m ON m.Id=am.MisconceptionId WHERE m.SubjectId=$subject;
      DELETE dbo.Misconceptions WHERE SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N'$email';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
