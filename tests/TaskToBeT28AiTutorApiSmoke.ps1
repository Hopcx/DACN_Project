# To-be T28 - Gia su AI "Vi sao em sai?" (cong AI gia): khoa theo trang thai (bai thi dang lam, chua duoc xem dap an), chi cau sai loai 1-3,
#   cache dung chung giua hoc vien theo lua chon, bao sai -> an, giang vien duyet (sua) / an, han muc ngay + ngan sach -> fallback,
#   4 nguon (luyen tap, xem lai luyen tap, xem lai bai thi, so loi sai), su kien do muc dung + bao cao khong lo hoc vien.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development, Ai__Enabled=true, Ai__Provider=fake) trỏ vào DB bản sao đã áp migration T28.
# Chỉ ghi bản sao; dọn trong finally. Không gọi Claude thật.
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
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true }
    if ($token) { $p.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $json) { $p.ContentType = 'application/json; charset=utf-8'; $p.Body = [Text.Encoding]::UTF8.GetBytes(($json | ConvertTo-Json -Compress -Depth 8)) }
    $r = Invoke-WebRequest @p
    $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    $isJson = "$($r.Headers['Content-Type'])" -match 'json'
    return @{ status = [int]$r.StatusCode; body = if ($text -and $isJson) { $text | ConvertFrom-Json } else { $null }; text = $text }
}
function Expect($actual, $expected, [string]$case) { if ("$actual" -cne "$expected") { throw "$case expected '$expected', got '$actual'" } }
function Pass([string]$case) { Write-Output "  PASS $case" }
function Err($r) { return "$($r.status)|$($r.body.message)" }
function CloneUser([Guid]$id, [string]$name, [Guid]$seed, [string]$level = '') {
    $levelSql = if ($level) { $level } else { 'LevelId' }
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T28 $name',N't28$name$tag',N't28$name$tag@example.invalid',PasswordHash,$levelSql,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t28$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }
function Tutor([string]$token, [string]$source, $context, $item, $question) {
    return Call 'POST' '/web/ai/tutor' $token @{ source = $source; contextId = $context; itemId = $item; questionId = $question }
}
function Ev([string]$token, [string]$source, $context, [string]$action, $artifact, $items) {
    return Call 'POST' '/web/ai/tutor/events' $token @{ source = $source; contextId = $context; action = $action; artifactId = $artifact; items = @($items) }
}
function Practice([string]$token, [string]$mode) {
    foreach ($n in 5..1) {
        $pr = Call 'POST' '/web/student/practice' $token @{ subjectId = $subject; questionCount = $n; revealMode = $mode }
        if ($pr.status -ne 409) { break }
    }
    Expect "$($pr.status)|$(@($pr.body.data.questions).Count)" '201|5' "practice create ($mode)"
    return $pr.body.data
}
function Q($practice, [string]$suffix) { return @($practice.questions | Where-Object { $_.content -like "*cau $suffix*" })[0] }
function Opt($q, [string]$content) { return @($q.options | Where-Object content -eq $content)[0].id }

$seed = [Guid]::Empty; $student2 = [Guid]::NewGuid(); $editor = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $mail = $null
$subject = 0; $exam = 0; $class = 0
try {
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?) — ngân sách sẽ lệch.' }
    $email = "t28seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T28 s0'; userName = "t28seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $tokenS2 = LoginToken (CloneUser $student2 'studenttwo' $seed)
    $editorEmail = CloneUser $editor 'editor' $seed '2'
    Sql "INSERT dbo.UserPermissions(UserId,PermissionId) VALUES ('$editor',1),('$editor',2);" | Out-Null
    $tokenE = LoginToken $editorEmail
    $tokenA = LoginToken (CloneUser $admin 'admin' $seed '1')

    # q1 (loại 2: OK / D1 / D2 / D3; D1 gắn hiểu sai; có lời giải câu + lời giải phương án OK) nằm trong đề có lịch đang mở;
    # q2 loại 4 (không hỗ trợ); q3 nội dung kích hoạt cổng giả từ chối; q4 loại 1 (Đúng/Sai); q5 loại 3.
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$editor';
INSERT dbo.Subjects(Name,Status) VALUES (N'T28 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T28 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,Explanation,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 $tag cau q1',N'Loi giai q1 $tag',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q1 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status,Explanation) VALUES (@q1,N'OK-$tag',1,1,N'OK dung vi $tag'),(@q1,N'D1-$tag',0,1,NULL),(@q1,N'D2-$tag',0,1,NULL),(@q1,N'D3-$tag',0,1,NULL);
INSERT dbo.Misconceptions(SubjectId,ChapterId,Name,NormalizedName,Description,Status,CreatedAt) VALUES (@s,@c1,N'HS $tag',N'hs $tag',N'Nham khai niem $tag',1,SYSUTCDATETIME());
DECLARE @m int=SCOPE_IDENTITY();
INSERT dbo.AnswerMisconceptions(AnswerId,MisconceptionId,CreatedAt) SELECT Id,@m,SYSUTCDATETIME() FROM dbo.Answers WHERE QuestionId=@q1 AND Content=N'D1-$tag';
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 $tag cau q2',SYSUTCDATETIME(),1,@s,4,@c1,1);
DECLARE @q2 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q2,N'abc',1,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 $tag cau q3 [ai-refuse]',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q3 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q3,N'A3',1,1),(@q3,N'B3',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 $tag cau q4',SYSUTCDATETIME(),1,@s,1,@c1,1);
DECLARE @q4 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q4,N'Dung4',1,1),(@q4,N'Sai4',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T28 $tag cau q5',SYSUTCDATETIME(),1,@s,3,@c1,1);
DECLARE @q5 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q5,N'A5',1,1),(@q5,N'B5',1,1),(@q5,N'C5',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T28 de $tag',@s,1,3,1,1,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T28',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (@v,@q1,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T28 $tag',N'T28-$tag',10,'$editor',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1),(@class,'$student2',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc)
VALUES (@e,N'T28 live',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
DECLARE @live int=SCOPE_IDENTITY();
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) VALUES (@class,@live);
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@q1,'|',@q2,'|',@q3,'|',@q4,'|',@q5,'|',@live);
"@
    $p = $ids.Split('|') | ForEach-Object { [int]$_ }
    $subject, $exam, $class, $q1, $q2, $q3, $q4, $q5, $sLive = $p
    $d1Id = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D1-$tag';")
    $d2Id = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D2-$tag';")

    Write-Output '== Trạng thái'
    $st = Call 'GET' '/web/ai/tutor/status' $tokenS
    Expect "$($st.status)|$($st.body.data.enabled)|$($st.body.data.locked)" '200|True|False' 'status student'
    Expect (Call 'GET' '/web/ai/tutor/status').status 401 'status anonymous'
    Pass 'đã bật, chưa khóa; chưa đăng nhập 401'

    Write-Output '== Luyện tập từng câu: chỉ sau khi chốt, chỉ câu sai, loại 1–3'
    $pa = Practice $tokenS 'perQuestion'
    $pa1 = Q $pa 'q1'; $pa2 = Q $pa 'q2'; $pa3 = Q $pa 'q3'; $pa4 = Q $pa 'q4'
    Expect (Err (Tutor $tokenS 'practice' $pa.id $pa1.id $null)) '403|AI_TUTOR_NOT_REVEALED' 'before check'
    $rev = $pa.revision
    $c1 = Call 'POST' "/web/student/practice/$($pa.id)/questions/$($pa1.id)/check" $tokenS @{ revision = $rev; selectedAnswerIds = @(Opt $pa1 "D1-$tag") }
    Expect "$($c1.status)|$($c1.body.data.result.isCorrect)" '200|False' 'check q1 wrong (D1)'
    $rev = $c1.body.data.revision
    $t1 = Tutor $tokenS 'practice' $pa.id $pa1.id $null
    Expect "$($t1.status)|$($t1.body.data.fallback)|$($t1.body.data.reviewed)|$($t1.body.data.cached)" '200|False|False|False' 'tutor q1 D1'
    if (-not $t1.body.data.content.hint.Contains("chọn `"D1-$tag`"") -or -not $t1.body.data.content.misconception.Contains("HS ${tag}: Nham khai niem $tag")) {
        throw "Tutor context missing selection / misconception: $($t1.text)" }
    if (-not $t1.body.data.content.explanation.Contains("OK-$tag") -or -not $t1.body.data.content.selfCheck) { throw 'Tutor level 3 / self-check missing' }
    $artD1 = $t1.body.data.artifactId
    Expect (Sql "SELECT CONCAT(Kind,'|',Status,'|',SelectionKey,'|',CostMicroUsd,'|',PromptVersion,'|',CASE WHEN CreatedBy='$seed' THEN 1 ELSE 0 END) FROM dbo.AiArtifacts WHERE Id='$artD1';") "tutorHint|draft|$d1Id|5600|tutor-hint/v1|1" 'artifact provenance'
    $t1b = Tutor $tokenS 'practice' $pa.id $pa1.id $null
    Expect "$($t1b.body.data.artifactId)|$($t1b.body.data.cached)" "$artD1|True" 'cache hit'
    $c4 = Call 'POST' "/web/student/practice/$($pa.id)/questions/$($pa4.id)/check" $tokenS @{ revision = $rev; selectedAnswerIds = @(Opt $pa4 'Dung4') }
    $rev = $c4.body.data.revision
    Expect (Err (Tutor $tokenS 'practice' $pa.id $pa4.id $null)) '400|AI_TUTOR_NOT_WRONG' 'correct answer'
    $c2 = Call 'POST' "/web/student/practice/$($pa.id)/questions/$($pa2.id)/check" $tokenS @{ revision = $rev; text = 'zzz' }
    $rev = $c2.body.data.revision
    Expect (Err (Tutor $tokenS 'practice' $pa.id $pa2.id $null)) '400|AI_UNSUPPORTED_TYPE' 'type 4'
    $c3 = Call 'POST' "/web/student/practice/$($pa.id)/questions/$($pa3.id)/check" $tokenS @{ revision = $rev; selectedAnswerIds = @(Opt $pa3 'B3') }
    $rev = $c3.body.data.revision
    $t3 = Tutor $tokenS 'practice' $pa.id $pa3.id $null
    Expect "$($t3.status)|$($t3.body.data.fallback)|$($t3.body.data.reason)|$($null -eq $t3.body.data.content)" '200|True|AI_REFUSED|True' 'gateway refusal → fallback'
    # Review R1: AI từ chối vẫn bị tính tiền (giả: 800 vào / 20 ra = 1800 µ$) → ghi bản ẩn làm cache âm, tính vào ngân sách + hạn mức
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MAX(Status),'|',MAX(CostMicroUsd),'|',MAX(ContentJson),'|',CASE WHEN MAX(CAST(CreatedBy AS nvarchar(36)))=N'$seed' THEN 1 ELSE 0 END) FROM dbo.AiArtifacts WHERE QuestionId=$q3;") '1|hidden|1800|{"error":"AI_REFUSED"}|1' 'refusal billed + negative cache'
    $t3b = Tutor $tokenS 'practice' $pa.id $pa3.id $null
    Expect "$($t3b.body.data.fallback)|$($t3b.body.data.reason)" 'True|AI_REFUSED' 'refusal cached (no second call)'
    Expect (Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE QuestionId=$q3;") '1' 'no second billed call'
    Expect (Err (Tutor $tokenS 'practice' $pa.id ([Guid]::NewGuid()) $null)) '404|AI_TUTOR_QUESTION_NOT_FOUND' 'unknown item'
    Expect (Err (Tutor $tokenS 'exam' $pa.id $pa1.id $null)) '400|AI_TUTOR_INVALID_SOURCE' 'bad source'
    Expect (Err (Tutor $tokenS 'notebook' $pa.id $null $q1)) '400|AI_TUTOR_INVALID_SOURCE' 'notebook with context'
    Pass 'trước khi chốt 403; sai → 3 nấc theo lựa chọn + hiểu sai; cache; đúng / loại 4 → 400; AI từ chối → fallback, vẫn tính tiền + cache âm'

    Write-Output '== Cache dùng chung giữa học viên; không đọc ngữ cảnh người khác'
    $pb = Practice $tokenS2 'perQuestion'
    $pb1 = Q $pb 'q1'
    Expect (Err (Tutor $tokenS2 'practice' $pa.id $pa1.id $null)) '404|AI_TUTOR_CONTEXT_NOT_FOUND' 'other student context'
    $null = Call 'POST' "/web/student/practice/$($pb.id)/questions/$($pb1.id)/check" $tokenS2 @{ revision = $pb.revision; selectedAnswerIds = @(Opt $pb1 "D1-$tag") }
    $tb = Tutor $tokenS2 'practice' $pb.id $pb1.id $null
    Expect "$($tb.status)|$($tb.body.data.artifactId)|$($tb.body.data.cached)" "200|$artD1|True" 'student2 same selection shares artifact'
    $pc = Practice $tokenS2 'perQuestion'
    $pc1 = Q $pc 'q1'
    $null = Call 'POST' "/web/student/practice/$($pc.id)/questions/$($pc1.id)/check" $tokenS2 @{ revision = $pc.revision; selectedAnswerIds = @(Opt $pc1 "D2-$tag") }
    $tc = Tutor $tokenS2 'practice' $pc.id $pc1.id $null
    Expect "$($tc.status)|$($tc.body.data.cached)|$($tc.body.data.artifactId -ne $artD1)" '200|False|True' 'different selection → new artifact'
    $artD2 = $tc.body.data.artifactId
    Expect (Sql "SELECT SelectionKey FROM dbo.AiArtifacts WHERE Id='$artD2';") "$d2Id" 'selection key D2'
    Pass 'học viên 2 cùng lựa chọn dùng lại; lựa chọn khác sinh bản mới; ngữ cảnh người khác 404'

    Write-Output '== Sự kiện đo mức dùng'
    $shown = Ev $tokenS 'practice' $pa.id 'shown' $null @(@{ itemId = $pa1.id }, @{ itemId = $pa3.id }, @{ itemId = $pa4.id }, @{ itemId = [Guid]::NewGuid() }, @{ itemId = $pa1.id })
    Expect "$($shown.status)|$($shown.body.data.recorded)" '200|2' 'shown batch skips correct / unknown / duplicate'
    Expect (Ev $tokenS 'practice' $pa.id 'shown' $null @(@{ itemId = $pa1.id })).body.data.recorded '0' 'shown dedupe'
    Expect (Ev $tokenS 'practice' $pa.id 'opened' $artD1 @(@{ itemId = $pa1.id })).body.data.recorded '1' 'opened'
    Expect (Ev $tokenS 'practice' $pa.id 'level3' $artD1 @(@{ itemId = $pa1.id })).body.data.recorded '1' 'level3'
    Expect (Ev $tokenS 'practice' $pa.id 'helpful' $artD1 @(@{ itemId = $pa1.id })).body.data.recorded '1' 'helpful'
    Expect (Ev $tokenS 'practice' $pa.id 'notHelpful' $artD1 @(@{ itemId = $pa1.id })).body.data.recorded '1' 'notHelpful'
    Expect (Sql "SELECT CONCAT(SUM(CASE WHEN Action='helpful' THEN 1 ELSE 0 END),'|',SUM(CASE WHEN Action='notHelpful' THEN 1 ELSE 0 END)) FROM dbo.AiTutorEvents WHERE UserId='$seed';") '0|1' 'helpful / notHelpful exclusive'
    Expect (Err (Ev $tokenS 'practice' $pa.id 'opened' ([Guid]::NewGuid()) @(@{ itemId = $pa1.id }))) '404|AI_ARTIFACT_NOT_FOUND' 'unknown artifact'
    Expect (Err (Ev $tokenS 'practice' $pa.id 'opened' $null @(@{ itemId = $pa1.id }))) '400|AI_TUTOR_INVALID_EVENT' 'artifact action without artifact'
    Expect (Err (Ev $tokenS 'practice' $pa.id 'deleteAll' $null @(@{ itemId = $pa1.id }))) '400|AI_TUTOR_INVALID_EVENT' 'unknown action'
    Expect (Err (Ev $tokenS 'practice' $pa.id 'shown' $null @())) '400|AI_TUTOR_INVALID_EVENT' 'empty items'
    Expect (Err (Ev $tokenS 'practice' $pa.id 'opened' $artD1 @(@{ itemId = $pa4.id }))) '400|AI_TUTOR_NOT_WRONG' 'artifact action on correct question'
    Expect (Err (Ev $tokenS2 'practice' $pc.id 'opened' $artD1 @(@{ itemId = $pc1.id }))) '404|AI_ARTIFACT_NOT_FOUND' 'artifact of another selection (review N5)'
    Pass 'lô "shown" bỏ câu không hợp lệ; chống trùng; hữu ích / chưa hữu ích loại trừ; kiểm bản + hành động'

    Write-Output '== Báo sai → ẩn; giảng viên duyệt (sửa) / ẩn'
    Expect (Ev $tokenS2 'practice' $pc.id 'report' $artD2 @(@{ itemId = $pc1.id })).status 200 'report'
    Expect (Sql "SELECT Status FROM dbo.AiArtifacts WHERE Id='$artD2';") 'flagged' 'flagged'
    $th = Tutor $tokenS2 'practice' $pc.id $pc1.id $null
    Expect "$($th.status)|$($th.body.data.fallback)|$($th.body.data.reason)" '200|True|AI_TUTOR_HIDDEN' 'flagged not shown, not regenerated'
    Expect (Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE QuestionId=$q1 AND Kind=N'tutorHint';") '2' 'no regeneration'
    Expect (Call 'GET' "/web/questions/$q1/ai/tutor-hints" $tokenS).status 403 'student cannot list'
    $list = Call 'GET' "/web/questions/$q1/ai/tutor-hints" $tokenE
    $flaggedRow = @($list.body.data | Where-Object id -eq $artD2)[0]
    Expect "$($list.status)|$(@($list.body.data).Count)|$($flaggedRow.status)|$($flaggedRow.reports)|$($flaggedRow.selected -join ',')" "200|2|flagged|1|D2-$tag" 'teacher list'
    if ($null -ne $flaggedRow.costUsd) { throw 'Teacher saw per-hint cost (review R2)' }
    Expect "$(@((Call 'GET' "/web/questions/$q1/ai/tutor-hints" $tokenA).body.data | Where-Object id -eq $artD2)[0].costUsd)" '0.0056' 'admin sees per-hint cost'
    Expect "$(@((Call 'GET' "/web/questions/$q3/ai/tutor-hints" $tokenE).body.data).Count)" '0' 'failed call not listed'
    $failedId = Sql "SELECT CAST(Id AS nvarchar(36)) FROM dbo.AiArtifacts WHERE QuestionId=$q3;"
    Expect (Err (Call 'POST' "/web/ai/tutor-hints/$failedId/approve" $tokenE @{ hint = 'x'; misconception = ''; explanation = 'y'; selfCheck = '' })) '404|AI_ARTIFACT_NOT_FOUND' 'failed call not approvable'
    $d1Row = @($list.body.data | Where-Object id -eq $artD1)[0]
    Expect "$($d1Row.opened)|$($d1Row.helpful)|$($d1Row.notHelpful)" '1|0|1' 'teacher list counts'
    Expect (Err (Call 'POST' "/web/ai/tutor-hints/$artD2/approve" $tokenE @{ hint = ''; misconception = ''; explanation = 'x'; selfCheck = '' })) '400|TUTOR_HINT_INVALID' 'invalid edit'
    Expect (Call 'POST' "/web/ai/tutor-hints/$artD2/approve" $tokenS @{ hint = 'x'; explanation = 'y' }).status 403 'student approve'
    Expect (Call 'POST' "/web/ai/tutor-hints/$artD2/approve" $tokenE @{ hint = "GV sua $tag"; misconception = ''; explanation = "GV giai thich $tag"; selfCheck = '' }).status 200 'approve edited'
    $ta = Tutor $tokenS2 'practice' $pc.id $pc1.id $null
    Expect "$($ta.body.data.fallback)|$($ta.body.data.reviewed)|$($ta.body.data.content.hint)|$($ta.body.data.artifactId)" "False|True|GV sua $tag|$artD2" 'approved edited shown'
    Expect (Sql "SELECT CONCAT(Status,'|',CASE WHEN ContentJson LIKE N'%GV sua%' THEN 1 ELSE 0 END,'|',CASE WHEN ApprovedContentJson LIKE N'%GV sua%' THEN 1 ELSE 0 END) FROM dbo.AiArtifacts WHERE Id='$artD2';") 'approved|0|1' 'original kept, edit separate'
    Expect (Call 'POST' "/web/ai/tutor-hints/$artD1/hide" $tokenE).status 200 'hide D1'
    Expect "$((Tutor $tokenS 'practice' $pa.id $pa1.id $null).body.data.reason)" 'AI_TUTOR_HIDDEN' 'hidden not shown'
    Expect (Err (Call 'POST' "/web/ai/tutor-hints/$([Guid]::NewGuid())/hide" $tokenE)) '404|AI_ARTIFACT_NOT_FOUND' 'hide unknown'
    Expect (Sql "SELECT CONCAT(SUM(CASE WHEN Action=N'ai.tutor.approve' THEN 1 ELSE 0 END),'|',SUM(CASE WHEN Action=N'ai.tutor.hide' THEN 1 ELSE 0 END)) FROM dbo.Logs WHERE ActorUserId='$editor';") '1|1' 'audit'
    if ((Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Description LIKE N'%GV sua%';") -ne '0') { throw 'Audit leaked content' }
    Pass 'báo sai → ẩn với mọi học viên, không sinh lại; GV duyệt bản sửa (giữ bản gốc) → bỏ nhãn; ẩn → fallback'

    Write-Output '== Xem lại luyện tập, ngân sách, hạn mức ngày'
    $pe = Practice $tokenS 'end'
    $pe1 = Q $pe 'q1'; $pe5 = Q $pe 'q5'
    Expect (Err (Tutor $tokenS 'practice' $pe.id $pe1.id $null)) '403|AI_TUTOR_NOT_REVEALED' 'end mode in progress (practice)'
    Expect (Err (Tutor $tokenS 'practiceReview' $pe.id $pe1.id $null)) '403|AI_TUTOR_NOT_REVEALED' 'end mode in progress (review)'
    $sv = Call 'PUT' "/web/student/practice/$($pe.id)/answers" $tokenS @{ revision = $pe.revision; answers = @(
        @{ questionId = $pe1.id; selectedAnswerIds = @(Opt $pe1 "D3-$tag") }, @{ questionId = $pe5.id; selectedAnswerIds = @(Opt $pe5 'C5') }) }
    Expect $sv.status 200 'save end session'
    Expect (Call 'POST' "/web/student/practice/$($pe.id)/finish" $tokenS @{ revision = $sv.body.data.revision }).status 200 'finish'
    Sql "INSERT dbo.AiArtifacts(Id,Kind,QuestionId,Status,Model,PromptVersion,InputHash,ContentJson,InputTokens,OutputTokens,CacheReadTokens,CostMicroUsd,CreatedBy,CreatedAtUtc)
      VALUES (NEWID(),N'optionExplanation',$q4,N'rejected',N'qa',N'qa',REPLICATE('0',64),N'[]',0,0,0,5000000,'$editor',SYSUTCDATETIME());" | Out-Null
    $tb5 = Tutor $tokenS 'practiceReview' $pe.id $pe5.id $null
    Expect "$($tb5.status)|$($tb5.body.data.fallback)|$($tb5.body.data.reason)" '200|True|AI_BUDGET_EXCEEDED' 'budget → fallback'
    Sql "DELETE dbo.AiArtifacts WHERE QuestionId=$q4 AND CostMicroUsd=5000000;" | Out-Null
    Sql "INSERT dbo.AiArtifacts(Id,Kind,QuestionId,Status,Model,PromptVersion,InputHash,ContentJson,InputTokens,OutputTokens,CacheReadTokens,CostMicroUsd,CreatedBy,CreatedAtUtc)
      SELECT NEWID(),N'tutorHint',$q4,N'hidden',N'qa',N'qa',REPLICATE('1',64),N'{}',0,0,0,0,'$seed',SYSUTCDATETIME() FROM (SELECT TOP 17 1 x FROM sys.objects) t;" | Out-Null
    # Học viên 1 đã có 1 bản (D1) + 1 lần gọi hỏng (q3, vẫn tính) + 17 = 19 < 20 → q5 được sinh (20); q1 (D3) chạm hạn mức
    $tq5 = Tutor $tokenS 'practiceReview' $pe.id $pe5.id $null
    Expect "$($tq5.status)|$($tq5.body.data.fallback)|$($tq5.body.data.cached)" '200|False|False' 'practice review q5 (type 3) generated'
    $tq1 = Tutor $tokenS 'practiceReview' $pe.id $pe1.id $null
    Expect "$($tq1.status)|$($tq1.body.data.fallback)|$($tq1.body.data.reason)" '200|True|AI_DAILY_LIMIT' 'daily limit → fallback'
    Expect (Tutor $tokenS 'practiceReview' $pe.id $pe5.id $null).body.data.cached 'True' 'cache hit served past limit'
    Sql "DELETE dbo.AiArtifacts WHERE QuestionId=$q4 AND Kind=N'tutorHint' AND Model=N'qa';" | Out-Null
    $tq1b = Tutor $tokenS 'practiceReview' $pe.id $pe1.id $null
    Expect "$($tq1b.body.data.fallback)|$($tq1b.body.data.cached)" 'False|False' 'after limit cleared'
    Pass 'chế độ "hiện khi kết thúc" chưa nộp → 403; hết ngân sách / hạn mức → fallback; trúng cache vẫn phục vụ'

    Write-Output '== Khóa khi đang thi; xem lại bài thi'
    $start = Call 'POST' "/web/exam-schedules/$sLive/attempts" $tokenS
    Expect $start.status 200 'start exam'
    $attempt = $start.body.data.attemptId
    Expect "$((Call 'GET' '/web/ai/tutor/status' $tokenS).body.data.locked)" 'True' 'status locked'
    Expect (Err (Tutor $tokenS 'practiceReview' $pe.id $pe5.id $null)) '403|AI_TUTOR_LOCKED_EXAM' 'locked even on cached practice review'
    Expect (Err (Tutor $tokenS 'notebook' $null $null $q1)) '403|AI_TUTOR_LOCKED_EXAM' 'locked notebook'
    Expect (Err (Ev $tokenS 'notebook' $null 'shown' $null @(@{ questionId = $q1 }))) '403|AI_TUTOR_LOCKED_EXAM' 'locked events (review N7)'
    $sq = @($start.body.data.questions)[0]
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $start.body.data.revision; answers = @(@{ questionId = $sq.id; selectedAnswerIds = @((Opt $sq "D2-$tag")) }) }
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save.body.data.revision }).status 200 'submit'
    Expect "$((Call 'GET' '/web/ai/tutor/status' $tokenS).body.data.locked)" 'False' 'unlocked after submit'
    Expect (Err (Tutor $tokenS 'examReview' $attempt $sq.id $null)) '403|AI_TUTOR_NOT_REVEALED' 'exam review before schedule end'
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLive;" | Out-Null
    $te = Tutor $tokenS 'examReview' $attempt $sq.id $null
    Expect "$($te.status)|$($te.body.data.artifactId)|$($te.body.data.reviewed)|$($te.body.data.cached)" "200|$artD2|True|True" 'exam review reuses approved D2'
    Expect (Err (Tutor $tokenS2 'examReview' $attempt $sq.id $null)) '404|AI_TUTOR_CONTEXT_NOT_FOUND' 'other student attempt'
    Pass 'lượt thi mở → 403 mọi nguồn; nộp xong mở khóa; xem lại bài thi theo điều kiện review, dùng lại bản đã duyệt'

    Write-Output '== Sổ lỗi sai: lựa chọn của lần sai gần nhất'
    Expect (Call 'GET' "/web/student/review/notebook?subjectId=$subject" $tokenS).status 200 'notebook sync'
    $tn = Tutor $tokenS 'notebook' $null $null $q1
    Expect "$($tn.status)|$($tn.body.data.artifactId)|$($tn.body.data.reviewed)" "200|$artD2|True" 'notebook uses last wrong selection (exam D2)'
    Expect (Err (Tutor $tokenS 'notebook' $null $null 2147480000)) '404|AI_TUTOR_QUESTION_NOT_FOUND' 'not in notebook'
    Expect (Err (Tutor $tokenS2 'notebook' $null $null $q5)) '404|AI_TUTOR_QUESTION_NOT_FOUND' 'other student notebook'
    Expect (Ev $tokenS 'notebook' $null 'shown' $null @(@{ questionId = $q1 })).body.data.recorded '1' 'notebook shown'
    Pass 'sổ lỗi sai lấy lựa chọn (Id phương án ngân hàng) từ QuestionOutcomes lần sai gần nhất; câu ngoài sổ 404'

    Write-Output '== Báo cáo mức dùng'
    Expect (Call 'GET' '/web/ai/tutor/usage' $tokenS).status 403 'student usage'
    $ue = Call 'GET' "/web/ai/tutor/usage?subjectId=$subject" $tokenE
    $t = $ue.body.data.total
    Expect "$($ue.status)|$($t.shown)|$($t.opened)|$($t.openRate)|$($t.level3)|$($t.notHelpful)|$($t.reports)|$($ue.body.data.generated)|$($null -eq $ue.body.data.costUsd)|$($ue.body.data.flaggedWaiting)|$($ue.body.data.failed)" '200|3|1|0.3333|1|1|1|5|True|0|1' 'teacher usage (no cost; 4 hints + 1 failed call)'
    $ua = Call 'GET' "/web/ai/tutor/usage?subjectId=$subject" $tokenA
    Expect "$($ua.status)|$($ua.body.data.costUsd)" '200|0.0242' 'admin usage cost (4 × 0.0056 + 0.0018 failed)'
    if ($ue.text -match "t28seed|studenttwo|OK-$tag|GV sua") { throw 'Usage leaked student / content' }
    $us = Call 'GET' '/web/ai/usage' $tokenA
    Expect "$($us.body.data.tutorCalls)|$($us.body.data.tutorCostUsd)|$($us.body.data.calls)" '5|0.0242|5' 'T27 usage separates tutor'
    Pass 'tỷ lệ mở theo môn, chi phí chỉ Admin, không có dữ liệu học viên'

    Write-Output 'TOBE_T28_AI_TUTOR_SMOKE=PASS'
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = "'$seed','$student2','$editor','$admin'"
    Clean "DELETE dbo.AiTutorEvents WHERE UserId IN ($users);"
    Clean "DELETE dbo.ReviewCardSources WHERE UserId IN ($users); DELETE dbo.ReviewCards WHERE UserId IN ($users);
      DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE te FROM dbo.AiTutorEvents te JOIN dbo.Questions q ON q.Id=te.QuestionId WHERE q.SubjectId=$subject;
      DELETE ai FROM dbo.AiArtifacts ai JOIN dbo.Questions q ON q.Id=ai.QuestionId WHERE q.SubjectId=$subject;
      DELETE am FROM dbo.AnswerMisconceptions am JOIN dbo.Answers a ON a.Id=am.AnswerId JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Misconceptions WHERE SubjectId=$subject;
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.AiArtifacts WHERE CreatedBy IN ($users) OR ReviewedBy IN ($users);
      DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't28seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
