param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T28 — runner smoke trình duyệt "Gia sư AI — Vì sao em sai?": tạo học viên (đăng ký thật) + admin; môn có q1 (OK/D1/D2/D3).
# Qua API: phiên luyện tập từng câu A chốt q1 sai (D1) rồi kết thúc (→ q1 vào sổ lỗi sai với lựa chọn D1); phiên B chốt q1 sai (D1),
# để đang làm. Chạy ../DACN_FE/tests/aiTutorBrowserSmoke.mjs; kiểm DB (một bản gợi ý dùng chung, đã duyệt; sự kiện mở / hữu ích / báo sai);
# dọn theo tag. Cần API (Development, Ai__Enabled=true, Ai__Provider=fake) ở $BaseUrl và Vite https://localhost:5173. Không gọi Claude thật.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
if (-not (Test-Path -LiteralPath '../DACN_FE/tests/aiTutorBrowserSmoke.mjs')) { throw 'Run from DACN_Project root; ../DACN_FE smoke not found.' }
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
      SELECT '$id',N'T28FE $name',N't28fe$name$tag',N't28fe$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t28fe$name$tag@example.invalid"
}
# Phiên luyện tập từng câu 1 câu (q1), chốt D1 (sai); -Finish thì kết thúc luôn
function PracticeWrong([string]$token, [switch]$Finish) {
    $pr = Call 'POST' '/web/student/practice' $token @{ subjectId = $subject; questionCount = 1; revealMode = 'perQuestion' }
    Expect "$($pr.status)|$(@($pr.body.data.questions).Count)" '201|1' 'practice create'
    $q = @($pr.body.data.questions)[0]
    $d1 = @($q.options | Where-Object content -eq "D1-$tag")[0].id
    $check = Call 'POST' "/web/student/practice/$($pr.body.data.id)/questions/$($q.id)/check" $token @{ revision = $pr.body.data.revision; selectedAnswerIds = @($d1) }
    Expect "$($check.status)|$($check.body.data.result.isCorrect)" '200|False' 'check D1'
    if ($Finish) { Expect (Call 'POST' "/web/student/practice/$($pr.body.data.id)/finish" $token @{ revision = $check.body.data.revision }).status 200 'finish' }
    return [string]$pr.body.data.id
}
$email = "t28feseed$tag@example.invalid"
$seed = [Guid]::Empty; $admin = [Guid]::NewGuid()
$mail = $null; $subject = 0; $class = 0
try {
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?).' }
    $r = Auth 'register' @{ fullName = 'T28FE seed'; userName = "t28feseed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }
    if ($r.status -ne 202) { throw "register $($r.status)" }
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    if ((Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status -ne 200) { throw 'verify failed' }
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $adminEmail = CloneUser $admin 1 'admin' $seed

    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
INSERT dbo.Subjects(Name,Status) VALUES (N'T28 FE mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T28 FE C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,Explanation,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 FE $tag cau q1',N'Loi giai q1 $tag',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q1 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q1,N'OK-$tag',1,1),(@q1,N'D1-$tag',0,1),(@q1,N'D2-$tag',0,1),(@q1,N'D3-$tag',0,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T28 FE $tag',N'T28FE-$tag',10,'$admin',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1);
COMMIT;
SELECT CONCAT(@s,'|',@q1,'|',@class);
"@
    $subject, $q1, $class = $ids.Split('|') | ForEach-Object { [int]$_ }
    $null = PracticeWrong $tokenS -Finish
    $practice = PracticeWrong $tokenS
    Expect (Call 'GET' "/web/student/review/notebook?subjectId=$subject" $tokenS).status 200 'notebook sync'

    $env:DACN_QA_ADMIN_EMAIL = $adminEmail; $env:DACN_QA_STUDENT_EMAIL = $email
    $env:DACN_QA_PASSWORD = $password; $env:DACN_QA_TAG = $tag; $env:DACN_QA_DATABASE = $Database
    $env:DACN_QA_Q1 = "$q1"; $env:DACN_QA_PRACTICE = $practice
    Push-Location ../DACN_FE
    try { & node tests/aiTutorBrowserSmoke.mjs; if ($LASTEXITCODE -ne 0) { throw 'T28 AI tutor browser smoke failed.' } }
    finally {
        Pop-Location
        Remove-Item Env:DACN_QA_ADMIN_EMAIL, Env:DACN_QA_STUDENT_EMAIL, Env:DACN_QA_PASSWORD, Env:DACN_QA_TAG,
            Env:DACN_QA_DATABASE, Env:DACN_QA_Q1, Env:DACN_QA_PRACTICE -ErrorAction SilentlyContinue
    }
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MAX(Status),'|',MAX(Kind)) FROM dbo.AiArtifacts WHERE QuestionId=$q1;") '1|approved|tutorHint' 'one shared tutor artifact, approved'
    Expect (Sql "SELECT CONCAT(SUM(CASE WHEN Action='shown' THEN 1 ELSE 0 END),'|',SUM(CASE WHEN Action='opened' THEN 1 ELSE 0 END),'|',
      SUM(CASE WHEN Action='level3' THEN 1 ELSE 0 END),'|',SUM(CASE WHEN Action='helpful' THEN 1 ELSE 0 END),'|',SUM(CASE WHEN Action='report' THEN 1 ELSE 0 END),'|',
      COUNT(DISTINCT Source)) FROM dbo.AiTutorEvents WHERE UserId='$seed';") '2|2|1|1|1|2' 'events shown/opened/level3/helpful/report over 2 sources'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$admin' AND Action=N'ai.tutor.approve';") '1' 'audit approve'
    Write-Output "TOBE_T28_AI_TUTOR_FRONTEND_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $admin) | ForEach-Object { "'$_'" }) -join ','
    Clean "DELETE dbo.AiTutorEvents WHERE UserId IN ($users);"
    Clean "DELETE dbo.ReviewCardSources WHERE UserId IN ($users); DELETE dbo.ReviewCards WHERE UserId IN ($users);
      DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);"
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE te FROM dbo.AiTutorEvents te JOIN dbo.Questions q ON q.Id=te.QuestionId WHERE q.SubjectId=$subject;
      DELETE ai FROM dbo.AiArtifacts ai JOIN dbo.Questions q ON q.Id=ai.QuestionId WHERE q.SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.AiArtifacts WHERE CreatedBy IN ($users) OR ReviewedBy IN ($users);
      DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N'$email';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
