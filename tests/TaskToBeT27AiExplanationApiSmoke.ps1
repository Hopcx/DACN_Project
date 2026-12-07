# To-be T27 - AI soan nhap loi giai tung phuong an (cong AI gia), giang vien duyet / bo / sua tay, ngan sach + han muc + chong bam,
#   snapshot v9 mang loi giai phuong an, hoc vien thay loi giai cua dap an dung + phuong an sai da chon (xem lai bai thi, kiem tra luyen tap).
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development, Ai__Enabled=true, Ai__Provider=fake) trỏ vào DB bản sao đã áp migration T27.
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
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T27 $name',N't27$name$tag',N't27$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t27$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }

$seed = [Guid]::Empty; $editor = [Guid]::NewGuid(); $editor2 = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $mail = $null
$subject = 0; $exam = 0; $class = 0
try {
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?) — ngân sách sẽ lệch.' }
    $email = "t27seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T27 s0'; userName = "t27seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $editorEmail = CloneUser $editor 2 'editor' $seed
    $editor2Email = CloneUser $editor2 2 'editortwo' $seed
    Sql "INSERT dbo.UserPermissions(UserId,PermissionId) VALUES ('$editor',1),('$editor',2),('$editor2',2);" | Out-Null
    $tokenE = LoginToken $editorEmail; $tokenE2 = LoginToken $editor2Email
    $tokenA = LoginToken (CloneUser $admin 1 'admin' $seed)

    # q1 (loại 2: OK / D1 / D2 / D3) nằm trong đề, có lịch đang mở; q2 (loại 1: OK / X) chưa dùng — bỏ nháp + nháp cũ;
    # q3 loại 4 (không hỗ trợ); q4 / q5 nội dung kích hoạt cổng giả từ chối / trả sai; q6 (loại 3) cho ngân sách & hạn mức.
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$editor';
INSERT dbo.Subjects(Name,Status) VALUES (N'T27 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T27 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q1',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q1 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q1,N'OK-$tag',1,1),(@q1,N'D1-$tag',0,1),(@q1,N'D2-$tag',0,1),(@q1,N'D3-$tag',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q2',SYSUTCDATETIME(),1,@s,1,@c1,1);
DECLARE @q2 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q2,N'Dung',1,1),(@q2,N'Sai',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q3',SYSUTCDATETIME(),1,@s,4,@c1,1);
DECLARE @q3 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q3,N'abc',1,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q4 [ai-refuse]',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q4 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q4,N'A',1,1),(@q4,N'B',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q5 [ai-bad]',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q5 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q5,N'A',1,1),(@q5,N'B',0,1);
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T27 $tag cau q6',SYSUTCDATETIME(),1,@s,3,@c1,1);
DECLARE @q6 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q6,N'A',1,1),(@q6,N'B',1,1),(@q6,N'C',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T27 de $tag',@s,1,3,1,1,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T27',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (@v,@q1,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T27 $tag',N'T27-$tag',10,'$editor',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc)
VALUES (@e,N'T27 live',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
DECLARE @live int=SCOPE_IDENTITY();
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) VALUES (@class,@live);
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@q1,'|',@q2,'|',@q3,'|',@q4,'|',@q5,'|',@q6,'|',@live);
"@
    $p = $ids.Split('|') | ForEach-Object { [int]$_ }
    $subject, $exam, $class, $q1, $q2, $q3, $q4, $q5, $q6, $sLive = $p

    Write-Output '== Trạng thái, quyền'
    $st = Call 'GET' '/web/ai/status' $tokenE
    Expect "$($st.status)|$($st.body.data.enabled)|$($st.body.data.dailyLimit)|$($st.body.data.todayUsed)|$($st.body.data.budgetExhausted)|$($null -eq $st.body.data.monthlyBudgetUsd)" '200|True|50|0|False|True' 'status editor (no budget numbers)'
    $sa = Call 'GET' '/web/ai/status' $tokenA
    Expect "$($sa.status)|$($sa.body.data.monthlyBudgetUsd)|$($sa.body.data.monthSpentUsd)" '200|5|0' 'status admin sees budget'
    Expect (Call 'GET' '/web/ai/status' $tokenS).status 403 'student status'
    Expect (Call 'POST' "/web/questions/$q1/ai/option-explanations" $tokenS).status 403 'student generate'
    Expect (Call 'GET' "/web/questions/$q1/explanations" $tokenS).status 403 'student explanations'
    Expect (Call 'GET' '/web/ai/usage' $tokenE).status 403 'editor usage'
    Pass 'đã bật; GV không thấy ngân sách, Admin thấy; học viên 403; thống kê chỉ Admin'

    Write-Output '== Sinh nháp, cache theo băm đầu vào'
    $g1 = Call 'POST' "/web/questions/$q1/ai/option-explanations" $tokenE
    Expect "$($g1.status)|$($g1.body.data.status)|$($g1.body.data.cached)|$(@($g1.body.data.items).Count)|$($g1.body.data.costUsd)|$($g1.body.data.promptVersion)" '200|draft|False|4|0.014|option-explanation/v1' 'generate q1'
    $art1 = $g1.body.data.id
    $g1b = Call 'POST' "/web/questions/$q1/ai/option-explanations" $tokenE
    Expect "$($g1b.status)|$($g1b.body.data.id)|$($g1b.body.data.cached)" "200|$art1|True" 'cache hit'
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',SUM(CostMicroUsd),'|',MAX(InputTokens),'|',MAX(OutputTokens),'|',MAX(Model),'|',MAX(LEN(InputHash))) FROM dbo.AiArtifacts WHERE QuestionId=$q1;") '1|14000|1000|500|fake-model|64' 'one artifact row; provenance'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'ai.generate';") '1' 'audit only uncached generate'
    if ((Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'ai.generate' AND Description LIKE N'%OK-$tag%';") -ne '0') { throw 'Audit leaked content' }
    $latest = Call 'GET' "/web/questions/$q1/ai/option-explanations" $tokenE
    Expect "$($latest.status)|$($latest.body.data.id)" "200|$art1" 'latest draft'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Answers WHERE QuestionId=$q1 AND Explanation IS NOT NULL;") '0' 'draft not written to answers'
    Pass 'nháp 4 phương án, chi phí 0.014 USD; lần 2 trả cache, không ghi thêm; audit không lộ nội dung'

    Write-Output '== Duyệt (sửa trước khi duyệt)'
    $okId = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'OK-$tag';")
    $d1Id = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D1-$tag';")
    $items = @($g1.body.data.items | ForEach-Object {
        $text = if ($_.answerId -eq $okId) { "Đúng vì lý do $tag" } else { $_.explanation }
        @{ answerId = $_.answerId; explanation = $text } })
    $ap = Call 'POST' "/web/ai/artifacts/$art1/approve" $tokenE @{ items = $items }
    Expect "$($ap.status)|$(@($ap.body.data | Where-Object { $_.explanation }).Count)|$(@($ap.body.data | Where-Object answerId -eq $okId)[0].explanation)" "200|4|Đúng vì lý do $tag" 'approve edited'
    Expect (Sql "SELECT CONCAT(Status,'|',CASE WHEN ReviewedBy='$editor' THEN 1 ELSE 0 END) FROM dbo.AiArtifacts WHERE Id='$art1';") 'approved|1' 'artifact approved'
    Expect (Err (Call 'POST' "/web/ai/artifacts/$art1/approve" $tokenE @{ items = $items })) '409|AI_ARTIFACT_NOT_DRAFT' 'approve twice'
    Expect (Err (Call 'POST' "/web/ai/artifacts/$art1/reject" $tokenE)) '409|AI_ARTIFACT_NOT_DRAFT' 'reject approved'
    Expect (Err (Call 'POST' "/web/ai/artifacts/$([Guid]::NewGuid())/approve" $tokenE @{ items = $items })) '404|AI_ARTIFACT_NOT_FOUND' 'approve unknown'
    $nd = Call 'GET' "/web/questions/$q1/ai/option-explanations" $tokenE
    Expect "$($nd.status)|$($null -eq $nd.body.data)" '200|True' 'no draft after approve'
    $d1Text = [string]@($ap.body.data | Where-Object answerId -eq $d1Id)[0].explanation
    # Review R1: bản đã duyệt không làm cache — gợi ý lại tạo nháp mới (bỏ đi để giữ lời giải đã duyệt)
    $g1c = Call 'POST' "/web/questions/$q1/ai/option-explanations" $tokenE
    Expect "$($g1c.status)|$($g1c.body.data.status)|$($g1c.body.data.cached)|$($g1c.body.data.id -ne $art1)" '200|draft|False|True' 'regenerate after approve'
    Expect (Call 'POST' "/web/ai/artifacts/$($g1c.body.data.id)/reject" $tokenE).status 200 'reject regenerated draft'
    Pass 'duyệt ghi Answers.Explanation (đã sửa tay); duyệt lại / bỏ → 409; không tìm thấy → 404'

    Write-Output '== Học viên làm bài thật: không lộ lời giải khi làm; xem lại thấy đáp án đúng + phương án sai đã chọn'
    $start = Call 'POST' "/web/exam-schedules/$sLive/attempts" $tokenS
    Expect $start.status 200 'start'
    if ($start.text.Contains("Đúng vì lý do $tag") -or $start.text.Contains($d1Text)) { throw 'Attempt DTO leaked option explanation' }
    $attempt = $start.body.data.attemptId
    Expect (Sql "SELECT JSON_VALUE(SnapshotJson,'$.version') FROM dbo.ExamAttempts WHERE Id='$attempt';") '9' 'snapshot v9'
    $sq = @($start.body.data.questions)[0]
    $pick = @($sq.options | Where-Object content -eq "D1-$tag")[0].id
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $start.body.data.revision; answers = @(@{ questionId = $sq.id; selectedAnswerIds = @($pick) }) }
    Expect $save.status 200 'save'
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save.body.data.revision }).status 200 'submit'
    # Sửa tay sau khi đã thi: bài đã nộp vẫn giữ lời giải trong snapshot
    $d2Id = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D2-$tag';")
    $put = Call 'PUT' "/web/questions/$q1/explanations" $tokenE @{ items = @(@{ answerId = $d1Id; explanation = "D1 sau thi $tag" }, @{ answerId = $d2Id; explanation = '' }) }
    Expect "$($put.status)|$(@($put.body.data | Where-Object answerId -eq $d1Id)[0].explanation)|$($null -eq @($put.body.data | Where-Object answerId -eq $d2Id)[0].explanation)" "200|D1 sau thi $tag|True" 'manual PUT on used question (empty = clear)'
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLive;" | Out-Null
    $review = Call 'GET' "/web/attempts/$attempt/review" $tokenS
    Expect $review.status 200 'review'
    $ro = @(@($review.body.data.questions)[0].options)
    $shown = @($ro | Where-Object { $_.explanation } | ForEach-Object { $_.content }) -join ','
    Expect $shown "OK-$tag,D1-$tag" 'review shows correct + chosen wrong only'
    Expect "$(@($ro | Where-Object content -eq "OK-$tag")[0].explanation)|$(@($ro | Where-Object content -eq "D1-$tag")[0].explanation)" "Đúng vì lý do $tag|$d1Text" 'review uses snapshot text'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'question.explanations';") '1' 'audit manual edit'
    Pass 'snapshot v9; DTO làm bài sạch; xem lại theo snapshot (sửa sau thi không đổi bài đã nộp); sửa tay câu đã dùng'

    Write-Output '== Kiểm sửa tay'
    Expect (Err (Call 'PUT' "/web/questions/$q1/explanations" $tokenE @{ items = @() })) '400|EXPLANATIONS_REQUIRED' 'empty items'
    Expect (Err (Call 'PUT' "/web/questions/$q1/explanations" $tokenE @{ items = @(@{ answerId = $okId; explanation = 'a' }, @{ answerId = $okId; explanation = 'b' }) })) '400|EXPLANATIONS_INVALID' 'duplicate'
    $q2Ok = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q2 AND Content=N'Dung';")
    Expect (Err (Call 'PUT' "/web/questions/$q1/explanations" $tokenE @{ items = @(@{ answerId = $q2Ok; explanation = 'x' }) })) '409|EXPLANATIONS_STALE' 'foreign answer'
    Expect (Err (Call 'PUT' "/web/questions/$q1/explanations" $tokenE @{ items = @(@{ answerId = $okId; explanation = ('x' * 2001) }) })) '400|EXPLANATION_TOO_LONG' 'too long'
    Expect (Err (Call 'PUT' "/web/questions/$q3/explanations" $tokenE @{ items = @(@{ answerId = 1; explanation = 'x' }) })) '400|AI_UNSUPPORTED_TYPE' 'type 4'
    Expect (Err (Call 'GET' '/web/questions/2147483000/explanations' $tokenE)) '404|QUESTION_NOT_FOUND' 'unknown question'
    Pass '400 / 409 / 404 đúng mã'

    Write-Output '== Bỏ nháp, nháp cũ khi phương án đổi'
    $g2 = Call 'POST' "/web/questions/$q2/ai/option-explanations" $tokenE
    Expect "$($g2.status)|$(@($g2.body.data.items).Count)" '200|2' 'generate q2'
    $rj = Call 'POST' "/web/ai/artifacts/$($g2.body.data.id)/reject" $tokenE
    Expect "$($rj.status)|$($rj.body.data)" '200|rejected' 'reject'
    Expect (Err (Call 'POST' "/web/ai/artifacts/$($g2.body.data.id)/reject" $tokenE)) '409|AI_ARTIFACT_NOT_DRAFT' 'reject twice'
    $g2b = Call 'POST' "/web/questions/$q2/ai/option-explanations" $tokenE
    Expect "$($g2b.status)|$($g2b.body.data.cached)|$($g2b.body.data.id -ne $g2.body.data.id)" '200|False|True' 'rejected not reused as cache'
    Sql "UPDATE dbo.Answers SET Status=0 WHERE QuestionId=$q2 AND Content=N'Sai'; INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES ($q2,N'Sai moi',0,1);" | Out-Null
    $newSai = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q2 AND Content=N'Sai moi';")
    Expect (Err (Call 'POST' "/web/ai/artifacts/$($g2b.body.data.id)/approve" $tokenE @{ items = @(@{ answerId = $newSai; explanation = 'x' }) })) '409|AI_ARTIFACT_STALE' 'stale draft'
    Expect (Sql "SELECT Status FROM dbo.AiArtifacts WHERE Id='$($g2b.body.data.id)';") 'draft' 'stale stays draft'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'ai.reject';") '2' 'audit reject (q1 regenerated + q2)'
    Pass 'bỏ → 409 lần 2; nháp đã bỏ không dùng lại làm cache; phương án đổi → AI_ARTIFACT_STALE'

    Write-Output '== Lỗi cổng AI, loại câu'
    Expect (Err (Call 'POST' "/web/questions/$q4/ai/option-explanations" $tokenE2)) '422|AI_REFUSED' 'refused'
    Expect (Err (Call 'POST' "/web/questions/$q5/ai/option-explanations" $tokenE2)) '502|AI_BAD_OUTPUT' 'bad output'
    Expect (Err (Call 'POST' "/web/questions/$q3/ai/option-explanations" $tokenE2)) '400|AI_UNSUPPORTED_TYPE' 'unsupported type'
    Expect (Err (Call 'POST' '/web/questions/2147483000/ai/option-explanations' $tokenE2)) '404|QUESTION_NOT_FOUND' 'unknown'
    Expect (Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE QuestionId IN ($q3,$q4,$q5);") '0' 'failures leave no artifact'
    Pass '422 / 502 / 400 / 404; lỗi không ghi nháp'

    Write-Output '== Ngân sách tháng, hạn mức ngày, chống bấm liên tục'
    Sql "INSERT dbo.AiArtifacts(Id,Kind,QuestionId,Status,Model,PromptVersion,InputHash,ContentJson,InputTokens,OutputTokens,CacheReadTokens,CostMicroUsd,CreatedBy,CreatedAtUtc)
      VALUES (NEWID(),N'optionExplanation',$q6,N'rejected',N'qa',N'qa',REPLICATE('0',64),N'[]',0,0,0,5000000,'$editor',SYSUTCDATETIME());" | Out-Null
    Expect (Err (Call 'POST' "/web/questions/$q6/ai/option-explanations" $tokenA)) '429|AI_BUDGET_EXCEEDED' 'budget'
    Expect (Call 'GET' '/web/ai/status' $tokenE).body.data.budgetExhausted 'True' 'status budget exhausted'
    Sql "DELETE dbo.AiArtifacts WHERE QuestionId=$q6 AND CostMicroUsd=5000000;" | Out-Null
    Sql "INSERT dbo.AiArtifacts(Id,Kind,QuestionId,Status,Model,PromptVersion,InputHash,ContentJson,InputTokens,OutputTokens,CacheReadTokens,CostMicroUsd,CreatedBy,CreatedAtUtc)
      SELECT NEWID(),N'optionExplanation',$q6,N'rejected',N'qa',N'qa',REPLICATE('1',64),N'[]',0,0,0,0,'$admin',SYSUTCDATETIME() FROM (SELECT TOP 50 1 x FROM sys.objects) t;" | Out-Null
    Expect (Err (Call 'POST' "/web/questions/$q6/ai/option-explanations" $tokenA)) '429|AI_DAILY_LIMIT' 'daily limit'
    Expect (Call 'GET' '/web/ai/status' $tokenA).body.data.todayUsed '50' 'status todayUsed'
    Sql "DELETE dbo.AiArtifacts WHERE QuestionId=$q6 AND CreatedBy='$admin';" | Out-Null
    $g6 = Call 'POST' "/web/questions/$q6/ai/option-explanations" $tokenA
    Expect "$($g6.status)|$(@($g6.body.data.items).Count)" '200|3' 'generate after limits cleared (type 3)'
    # Review N5: chỉ lượt sắp gọi AI thật bị đếm (lượt 404 / trúng cache không tính). Admin đã dùng 3 lượt (ngân sách, hạn mức, q6).
    Expect (Call 'POST' "/web/questions/$q6/ai/option-explanations" $tokenA).body.data.cached 'True' 'cache hit not counted'
    Expect (Call 'POST' '/web/questions/2147483000/ai/option-explanations' $tokenA).status 404 '404 not counted'
    $codes = @(1..4 | ForEach-Object { (Call 'POST' "/web/questions/$q4/ai/option-explanations" $tokenA).status })
    Expect ($codes -join ',') '422,422,422,429' '6 real calls per minute then AI_RATE_LIMITED'
    Expect (Err (Call 'POST' "/web/questions/$q4/ai/option-explanations" $tokenA)) '429|AI_RATE_LIMITED' 'rate limited code'
    Expect (Call 'POST' "/web/questions/$q6/ai/option-explanations" $tokenA).body.data.cached 'True' 'cache hit still served while limited'
    $us = Call 'GET' '/web/ai/usage' $tokenA
    Expect $us.status 200 'usage admin'
    if ($us.text -match 'OK-|Đúng vì') { throw 'Usage leaked content' }
    Pass 'ngân sách → 429; hạn mức ngày → 429; 6 lượt / phút; thống kê Admin không lộ nội dung'

    Write-Output '== Luyện tập: kiểm tra từng câu trả lời giải đáp án đúng + phương án đã chọn'
    # Lấy trọn kho câu của môn (số câu hợp lệ = kích thước kho) để chắc chắn có q1
    foreach ($n in 6..1) {
        $pr = Call 'POST' '/web/student/practice' $tokenS @{ subjectId = $subject; questionCount = $n; revealMode = 'perQuestion' }
        if ($pr.status -ne 409) { break }
    }
    Expect $pr.status 201 'practice create'
    if ($pr.text.Contains("Đúng vì lý do $tag")) { throw 'Practice DTO leaked option explanation' }
    $pq = @($pr.body.data.questions | Where-Object { $_.content -like '*cau q1' })[0]
    $wrong = @($pq.options | Where-Object content -eq "D3-$tag")[0].id
    $chk = Call 'POST' "/web/student/practice/$($pr.body.data.id)/questions/$($pq.id)/check" $tokenS @{ revision = $pr.body.data.revision; selectedAnswerIds = @($wrong) }
    Expect $chk.status 200 'check'
    $oe = @($chk.body.data.result.optionExplanations)
    # D3 có lời giải từ nháp AI đã duyệt; D1, D2 không được chọn → không hiện
    $d3Text = [string](Sql "SELECT Explanation FROM dbo.Answers WHERE QuestionId=$q1 AND Content=N'D3-$tag';")
    Expect "$($oe.Count)|$(@($oe | Where-Object explanation -eq "Đúng vì lý do $tag").Count)|$(@($oe | Where-Object explanation -eq $d3Text).Count)" '2|1|1' 'check optionExplanations'
    Pass 'kiểm tra trả 2 lời giải (đúng + đã chọn)'

    Write-Output 'TOBE_T27_AI_EXPLANATION_SMOKE=PASS'
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = "'$seed','$editor','$editor2','$admin'"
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
      DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't27seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
