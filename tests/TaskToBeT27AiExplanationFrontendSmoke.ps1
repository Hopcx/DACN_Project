param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T27 — runner smoke trình duyệt "lời giải từng phương án + nháp AI": tạo học viên (đăng ký thật) + admin; môn có q1, q2
# (một đáp án OK/D1/D2/D3) trong đề, lớp có học viên; qua API: admin viết tay lời giải q2 (OK, D1, D2); học viên làm bài thật
# (q1 đúng, q2 chọn D1) rồi lịch kết thúc. Chạy ../DACN_FE/tests/aiExplanationBrowserSmoke.mjs; kiểm DB (nháp AI đã duyệt,
# lời giải A đã sửa, B sửa tay); dọn theo tag.
# Cần API (Development, Ai__Enabled=true, Ai__Provider=fake) ở $BaseUrl và Vite https://localhost:5173. Không gọi Claude thật.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/aiExplanationBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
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
      SELECT '$id',N'T27FE $name',N't27fe$name$tag',N't27fe$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t27fe$name$tag@example.invalid"
}
$email = "t27feseed$tag@example.invalid"
$seed = [Guid]::Empty; $admin = [Guid]::NewGuid()
$mail = $null; $subject = 0; $exam = 0; $class = 0
try {
    # Thẻ chi phí trên tổng quan kiểm $0.014 (một lượt của cổng giả) → tháng này phải chưa có lượt AI nào
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?).' }
    $r = Auth 'register' @{ fullName = 'T27FE seed'; userName = "t27feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $adminEmail = CloneUser $admin 1 'admin' $seed
    $tokenA = [string](Auth 'login' @{ keyword = $adminEmail; password = $password }).body.data.accessToken

    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$admin';
INSERT dbo.Subjects(Name,Status) VALUES (N'T27 FE mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T27 FE C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 FE $tag cau q1',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q1 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q1,N'OK-$tag',1,1),(@q1,N'D1-$tag',0,1),(@q1,N'D2-$tag',0,1),(@q1,N'D3-$tag',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 FE $tag cau q2',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q2 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q2,N'OK-$tag',1,1),(@q2,N'D1-$tag',0,1),(@q2,N'D2-$tag',0,1),(@q2,N'D3-$tag',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T27 FE de $tag',@s,2,3,1,2,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T27FE',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (@v,@q1,1),(@v,@q2,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T27 FE $tag',N'T27FE-$tag',10,'$admin',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc)
VALUES (@e,N'T27FE live',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
DECLARE @live int=SCOPE_IDENTITY();
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) VALUES (@class,@live);
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@q1,'|',@q2,'|',@live);
"@
    $p = $ids.Split('|') | ForEach-Object { [int]$_ }
    $subject, $exam, $class, $q1, $q2, $sLive = $p

    # Lời giải tay của q2 trước khi thi (snapshot v9 chụp lại)
    $q2Answers = @{}
    foreach ($k in 'OK', 'D1', 'D2') { $q2Answers[$k] = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q2 AND Content=N'$k-$tag';") }
    $put = Call 'PUT' "/web/questions/$q2/explanations" $tokenA @{ items = @(
        @{ answerId = $q2Answers.OK; explanation = "Q2 OK vi $tag" }, @{ answerId = $q2Answers.D1; explanation = "Q2 D1 vi $tag" },
        @{ answerId = $q2Answers.D2; explanation = "Q2 D2 vi $tag" }) }
    Expect $put.status 200 'explanations q2'

    # Học viên làm bài thật: q1 đúng, q2 chọn D1; rồi lịch kết thúc
    $start = Call 'POST' "/web/exam-schedules/$sLive/attempts" $tokenS
    Expect $start.status 200 'start'
    $attempt = [string]$start.body.data.attemptId
    $answers = @(@($start.body.data.questions) | ForEach-Object {
        $pick = if ($_.content -like '*q1') { "OK-$tag" } else { "D1-$tag" }
        @{ questionId = $_.id; selectedAnswerIds = @(@($_.options | Where-Object content -eq $pick)[0].id) } })
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $start.body.data.revision; answers = $answers }
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save.body.data.revision }).status 200 'submit'
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLive;" | Out-Null

    $env:DACN_QA_ADMIN_EMAIL = $adminEmail; $env:DACN_QA_STUDENT_EMAIL = $email
    $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag; $env:DACN_QA_DATABASE = $Database
    $env:DACN_QA_Q1 = "$q1"; $env:DACN_QA_ATTEMPT = $attempt
    Push-Location ../DACN_FE
    try { & node tests/aiExplanationBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T27 AI explanation browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_ADMIN_EMAIL, Env:DACN_QA_STUDENT_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG,
            Env:DACN_QA_DATABASE, Env:DACN_QA_Q1, Env:DACN_QA_ATTEMPT -ErrorAction SilentlyContinue
    }
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MAX(Status),'|',SUM(CostMicroUsd)) FROM dbo.AiArtifacts WHERE QuestionId=$q1;") '1|approved|14000' 'one approved AI artifact'
    Expect (Sql "SELECT Explanation FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'OK-$tag';") "Đúng vì FE $tag" 'edited A saved on approve'
    Expect (Sql "SELECT Explanation FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D1-$tag';") "B sai vì FE $tag" 'manual B saved'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Answers WHERE QuestionId=$q1 AND Explanation LIKE N'%Thử nghiệm%';") '2' 'other options keep AI draft text'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$admin' AND Action IN (N'ai.generate',N'ai.approve',N'question.explanations');") '4' 'audit generate/approve/2 manual'
    Write-Output "TOBE_T27_AI_EXPLANATION_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $admin) | ForEach-Object { "'$_'" }) -join ','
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
    if ($subject -gt 0) { Clean "DELETE ai FROM dbo.AiArtifacts ai JOIN dbo.Questions q ON q.Id=ai.QuestionId WHERE q.SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.AiArtifacts WHERE CreatedBy IN ($users) OR ReviewedBy IN ($users);
      DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N'$email';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
