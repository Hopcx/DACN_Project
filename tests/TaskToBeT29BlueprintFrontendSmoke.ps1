param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T29 — runner smoke trình duyệt "ma trận đề + AI soạn nháp câu": tạo admin (đăng ký thật rồi nhân bản, level 1); môn có chương C1
# với 4 câu lẻ mức 1 và 1 câu mức 2; bài thi nháp 3 câu. Chạy ../DACN_FE/tests/blueprintBrowserSmoke.mjs; kiểm DB (ma trận đã lưu,
# câu nháp AI đã duyệt, 2 mã đề nháp đúng ma trận, audit); dọn theo tag.
# Cần API (Development, Ai__Enabled=true, Ai__Provider=fake) ở $BaseUrl và Vite https://localhost:5173. Không gọi Claude thật.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/blueprintBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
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
$email = "t29feseed$tag@example.invalid"
$seed = [Guid]::Empty; $admin = [Guid]::NewGuid()
$mail = $null; $subject = 0; $exam = 0
try {
    # Dòng "Soạn nháp câu hỏi: 1 lượt" trên tổng quan → tháng này phải chưa có lượt AI nào
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?).' }
    $r = Auth 'register' @{ fullName = 'T29FE seed'; userName = "t29feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $seed = [Guid](Auth 'login' @{ keyword = $email; password = $password }).body.data.userId
    $adminEmail = "t29feadmin$tag@example.invalid"
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$admin',N'T29FE admin',N't29feadmin$tag',N'$adminEmail',PasswordHash,1,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null

    $subjectName = "T29 FE mon $tag"
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
INSERT dbo.Subjects(Name,Status) VALUES (N'$subjectName',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T29 FE C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
DECLARE @n int=1, @qid int;
WHILE @n <= 5 BEGIN
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId)
  VALUES (CONCAT(N'T29 FE $tag cau ',@n),SYSUTCDATETIME(),1,@s,2,@c1,CASE WHEN @n<=4 THEN 1 ELSE 2 END);
  SET @qid=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@qid,CONCAT(N'OK-',@n),1,1),(@qid,CONCAT(N'SAI-',@n),0,1);
  SET @n+=1;
END
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult) VALUES(N'T29 FE de $tag',@s,3,1,2,3,1,30,1);
DECLARE @e int=SCOPE_IDENTITY();
COMMIT;
SELECT CONCAT(@s,'|',@e);
"@
    $p = $ids.Split('|') | ForEach-Object { [int]$_ }
    $subject, $exam = $p

    $env:DACN_QA_ADMIN_EMAIL = $adminEmail; $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag
    $env:DACN_QA_DATABASE = $Database; $env:DACN_QA_SUBJECT_NAME = $subjectName
    Push-Location ../DACN_FE
    try { & node tests/blueprintBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T29 blueprint browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_ADMIN_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG, Env:DACN_QA_DATABASE, Env:DACN_QA_SUBJECT_NAME -ErrorAction SilentlyContinue
    }
    Expect (Sql "SELECT CONCAT(b.VariantCount,'|',STRING_AGG(CONCAT(JSON_VALUE(j.value,'`$.questionLevelId'),'x',JSON_VALUE(j.value,'`$.count')),',') WITHIN GROUP (ORDER BY j.[key])) FROM dbo.ExamBlueprints b CROSS APPLY OPENJSON(b.CellsJson) j WHERE b.ExamId=$exam GROUP BY b.VariantCount;") '2|1x1,2x2' 'blueprint saved'
    Expect (Sql "SELECT CONCAT(q.Status,'|',a.Status,'|',q.QuestionLevelId) FROM dbo.AiArtifacts a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE a.Kind=N'questionDraft' AND a.SubjectId=$subject;") '1|approved|2' 'AI draft approved in cell'
    Expect (Sql "SELECT STRING_AGG(CONCAT(Code,':',Status,':',L2),',') WITHIN GROUP (ORDER BY Code) FROM (SELECT d.Code, d.Status, (SELECT COUNT(*) FROM dbo.ExamDetailQuestions x JOIN dbo.Questions q ON q.Id=x.QuestionId WHERE x.ExamDetailId=d.Id AND q.QuestionLevelId=2) AS L2 FROM dbo.ExamDetails d WHERE d.ExamId=$exam) t;") 'MD01:2:2,MD02:2:2' 'two draft variants following the matrix'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ExamDetailQuestions x JOIN dbo.ExamDetails d ON d.Id=x.ExamDetailId WHERE d.ExamId=$exam;") '6' 'three questions per variant'
    Expect (Sql "SELECT STRING_AGG(CONCAT(Action,'=',n),',') WITHIN GROUP (ORDER BY Action) FROM (SELECT Action, COUNT(*) n FROM dbo.Logs WHERE ActorUserId='$admin' AND Action IN (N'exam.blueprint',N'exam.blueprint.variants',N'ai.question-draft',N'ai.question-draft.approve') GROUP BY Action) t;") 'ai.question-draft=1,ai.question-draft.approve=1,exam.blueprint=1,exam.blueprint.variants=1' 'audit'
    Write-Output "TOBE_T29_BLUEPRINT_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $admin) | ForEach-Object { "'$_'" }) -join ','
    if ($exam -gt 0) { Clean "DELETE dbo.ExamBlueprints WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    Clean "DELETE dbo.AiArtifacts WHERE CreatedBy IN ($users) OR ReviewedBy IN ($users);"
    if ($subject -gt 0) { Clean "DELETE ai FROM dbo.AiArtifacts ai WHERE ai.SubjectId=$subject;
      DELETE am FROM dbo.AnswerMisconceptions am JOIN dbo.Answers a ON a.Id=am.AnswerId JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N'$email';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
