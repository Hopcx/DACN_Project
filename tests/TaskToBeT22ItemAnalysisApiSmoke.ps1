# To-be T22 - Chat luong cau hoi (item analysis) + muc thanh thao co khoang tin cay:
#   GET /web/teacher/classes/{id}/item-analysis[?scheduleId=], GET /web/questions/{id}/statistics,
#   tags/mastery trong GET /web/teacher/classes/{id}/analysis va GET /web/student/analysis, 2 sheet moi trong report.xlsx.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development) trỏ vào DB bản sao. Chỉ ghi vào DB bản sao; fixture dọn trong finally.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
Add-Type -AssemblyName System.IO.Compression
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
function Call([string]$method, [string]$url, [string]$token = '') {
    $args2 = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true }
    if ($token) { $args2.Headers = @{ Authorization = "Bearer $token" } }
    $r = Invoke-WebRequest @args2
    $text = if ($r.Headers['Content-Type'] -match 'json') { $r.Content } else { $null }
    return @{ status = [int]$r.StatusCode; body = if ($text) { $text | ConvertFrom-Json } else { $null }; text = [string]$text; raw = $r }
}
function Expect($actual, $expected, [string]$case) { if ($actual -ne $expected) { throw "$case expected '$expected', got '$actual'" } }
function Pass([string]$case) { Write-Output "  PASS $case" }
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T22 $name',N't22$name$tag',N't22$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t22$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }
function FindMail([string]$email) {
    return Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
}
function MailToken($mail) { return [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }

$seed = [Guid]::Empty; $teacherA = [Guid]::NewGuid(); $teacherB = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $outsider = [Guid]::NewGuid()
$clones = 1..29 | ForEach-Object { [Guid]::NewGuid() }
$exam = 0; $class = 0; $subject = 0; $tagId = 0; $mail = $null
try {
    $email = "t22seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T22 s0'; userName = "t22seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = FindMail $email
    Expect (Auth 'verify-email' @{ token = (MailToken $mail) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $studentToken = [string]$login.body.data.accessToken
    $tokenA = LoginToken (CloneUser $teacherA 3 'teachera' $seed)
    $tokenB = LoginToken (CloneUser $teacherB 3 'teacherb' $seed)
    $adminToken = LoginToken (CloneUser $admin 1 'admin' $seed)
    for ($i = 0; $i -lt 29; $i++) { CloneUser $clones[$i] 4 "s$($i + 1)" $seed | Out-Null }
    CloneUser $outsider 4 'outsider' $seed | Out-Null
    $m = @($seed) + $clones   # S0..S29, năng lực tăng theo chỉ số

    # sA (đã công bố): 30 học viên làm q1..q5 (loại 2, phương án OK / D1 / D2 / D3).
    #   q1 TỐT: đúng khi i >= 15, sai chọn D1; D3 không ai chọn → "phương án không hiệu quả". Gắn tag T22.
    #   q2 NGHI SAI ĐÁP ÁN: đúng khi i < 15, sai chọn D2 (nhóm giỏi chọn D2).
    #   q3..q5 câu neo: đúng khi i >= 10 / 15 / 20.
    #   S29 có thêm lượt bị hủy (đúng hết, cao điểm hơn) — không tính; người ngoài lớp làm sA (q1 đúng) — chỉ tính ở thống kê ngân hàng.
    # sB (đã công bố): q6, 5 học viên (S0..S4) → ít dữ liệu. sC (chưa công bố): S0 làm q1 — không tính ở lớp.
    $okRule = @{ 1 = { param($i) $i -ge 15 }; 2 = { param($i) $i -lt 15 }; 3 = { param($i) $i -ge 10 }; 4 = { param($i) $i -ge 15 }; 5 = { param($i) $i -ge 20 } }
    $att = @(); $out = @()
    for ($i = 0; $i -lt 30; $i++) {
        $tot = @(1..5 | Where-Object { & $okRule[$_] $i }).Count
        $att += "('A$i','$($m[$i])','sA',$tot,0)"
        foreach ($q in 1..5) {
            $right = & $okRule[$q] $i
            $pick = if ($right) { 'ok' } elseif ($q -eq 2) { 'd2' } else { 'd1' }
            $out += "('A$i',$q,$(if ($right) { 1 } else { 0 }),'$pick')"
        }
        if ($i -lt 5) { $att += "('B$i','$($m[$i])','sB',1,0)"; $out += "('B$i',6,1,'ok')" }
    }
    $att += "('A29void','$($m[29])','sA',5,1)", "('Aout','$outsider','sA',1,0)", "('C0','$($m[0])','sC',1,0)"
    foreach ($q in 1..5) { $out += "('A29void',$q,1,'ok')" }
    $out += "('Aout',1,1,'ok')", "('C0',1,1,'ok')"
    $members = (($m | ForEach-Object { "(@class,'$_',1)" }) -join ',')
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$seed';
INSERT dbo.Subjects(Name,Status) VALUES (N'T22 môn $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T22 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Tags(Name,NormalizedName,Status,CreatedAt) VALUES (N'T22 tag $tag',N't22 tag $tag',1,SYSUTCDATETIME()); DECLARE @tag int=SCOPE_IDENTITY();
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T22 đề $tag',@s,5,3,1,10,3,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T22',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
DECLARE @QT TABLE(N int, QId int, OkId int, D1Id int, D2Id int, D3Id int);
DECLARE @n int=1, @q int;
WHILE @n <= 6 BEGIN
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId)
  VALUES (CONCAT(N'T22 $tag câu q',@n),SYSUTCDATETIME(),1,@s,2,@c1,2);
  SET @q=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK-$tag',1,1);
  INSERT @QT(N,QId,OkId) VALUES (@n,@q,SCOPE_IDENTITY());
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D1-$tag',0,1); UPDATE @QT SET D1Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D2-$tag',0,1); UPDATE @QT SET D2Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D3-$tag',0,1); UPDATE @QT SET D3Id=SCOPE_IDENTITY() WHERE N=@n;
  SET @n+=1;
END
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T22 $tag',N'T22-$tag',40,'$teacherA',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES $members;
DECLARE @past datetime2=DATEADD(hour,-3,SYSUTCDATETIME()), @ended datetime2=DATEADD(hour,-1,SYSUTCDATETIME());
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES (@e,N'T22 sA',@past,@ended,1,1),(@e,N'T22 sB',@past,DATEADD(minute,5,@ended),1,1),(@e,N'T22 sC',@past,@ended,1,1);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e;
DECLARE @ST TABLE(K nvarchar(5), Id int);
INSERT @ST SELECT REPLACE(Title,N'T22 ',N''),Id FROM dbo.ExamSchedules WHERE ExamId=@e;
DECLARE @snapA nvarchar(max)=(SELECT 8 AS version, (SELECT 1 AS point, q.QId AS sourceQuestionId, 2 AS questionTypeId,
  (SELECT x.Id AS sourceAnswerId, CAST(x.Ok AS bit) AS isCorrect FROM (VALUES (q.OkId,1),(q.D1Id,0),(q.D2Id,0),(q.D3Id,0)) x(Id,Ok) FOR JSON PATH) AS options
  FROM @QT q WHERE q.N<=5 ORDER BY q.N FOR JSON PATH) AS questions FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @snapB nvarchar(max)=(SELECT 8 AS version, (SELECT 1 AS point, q.QId AS sourceQuestionId, 2 AS questionTypeId,
  (SELECT x.Id AS sourceAnswerId, CAST(x.Ok AS bit) AS isCorrect FROM (VALUES (q.OkId,1),(q.D1Id,0),(q.D2Id,0),(q.D3Id,0)) x(Id,Ok) FOR JSON PATH) AS options
  FROM @QT q WHERE q.N=6 FOR JSON PATH) AS questions FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @A TABLE(K nvarchar(10), U uniqueidentifier, S nvarchar(5), Total int, Voided bit, Id uniqueidentifier DEFAULT NEWID());
INSERT @A(K,U,S,Total,Voided) VALUES $($att -join ',');
INSERT dbo.ExamAttempts(Id,UserId,ExamScheduleId,ExamId,ExamDetailId,StartedAtUtc,DeadlineUtc,FinishedAtUtc,State,Revision,SnapshotJson,DraftJson,PassMark,AllowViewResult)
SELECT a.Id,a.U,s.Id,@e,@v,@past,DATEADD(minute,30,@past),DATEADD(minute,20,@past),N'submitted',0,CASE WHEN a.S=N'sB' THEN @snapB ELSE @snapA END,N'[]',3,
  CASE WHEN a.S=N'sC' THEN 0 ELSE 1 END
FROM @A a JOIN @ST s ON s.K=a.S;
INSERT dbo.ExamAttemptSubmissions(ExamAttemptId,SubmittedAtUtc,TimeTakenSeconds,TotalMark,IsPassed,AnswersJson,VoidedAtUtc,VoidReason)
SELECT Id,DATEADD(minute,20,@past),60,Total,CASE WHEN Total>=3 THEN 1 ELSE 0 END,N'[]',CASE WHEN Voided=1 THEN SYSUTCDATETIME() END,CASE WHEN Voided=1 THEN N'T22 QA' END FROM @A;
DECLARE @O TABLE(K nvarchar(10), N int, Ok bit, Pick nvarchar(3));
INSERT @O VALUES $($out -join ',');
INSERT dbo.QuestionOutcomes(SourceKind,SourceId,SnapshotQuestionId,UserId,SubjectId,ExamScheduleId,SourceQuestionId,ChapterId,TagIdsJson,IsCorrect,ScoreFraction,IsAnswered,SelectedAnswerIdsJson,FinishedAtUtc,ClassificationSource)
SELECT N'exam',a.Id,NEWID(),a.U,@s,s.Id,q.QId,@c1,CASE WHEN o.N=1 THEN CONCAT('[',@tag,']') ELSE N'[]' END,o.Ok,CAST(o.Ok AS decimal(5,4)),1,
  CONCAT('[',CASE o.Pick WHEN 'ok' THEN q.OkId WHEN 'd1' THEN q.D1Id ELSE q.D2Id END,']'),DATEADD(minute,20,@past),N'snapshot'
FROM @O o JOIN @A a ON a.K=o.K JOIN @ST s ON s.K=a.S JOIN @QT q ON q.N=o.N;
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@tag,'|',(SELECT QId FROM @QT WHERE N=1),'|',(SELECT QId FROM @QT WHERE N=2),'|',(SELECT QId FROM @QT WHERE N=6),'|',
  (SELECT Id FROM @ST WHERE K=N'sB'),'|',(SELECT Id FROM @ST WHERE K=N'sC'));
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $tagId = [int]$p[3]
    $q1 = [int]$p[4]; $q2 = [int]$p[5]; $q6 = [int]$p[6]; $sB = [int]$p[7]; $sC = [int]$p[8]
    $url = "/web/teacher/classes/$class/item-analysis"

    Write-Output '== Quyền'
    Expect (Call 'GET' $url).status 401 'anonymous'
    Expect (Call 'GET' $url $studentToken).status 403 'student'
    Expect (Call 'GET' $url $tokenB).status 404 'other teacher'
    Expect (Call 'GET' $url $adminToken).status 200 'admin'
    Expect (Call 'GET' "/web/questions/$q1/statistics" $studentToken).status 403 'student → question statistics'
    Expect (Call 'GET' "/web/questions/2147483000/statistics" $adminToken).status 404 'unknown question'
    Pass '401/403/404/200'

    Write-Output '== Chất lượng câu hỏi của lớp'
    $r = Call 'GET' $url $tokenA
    Expect $r.status 200 'teacher A'; $d = $r.body.data
    Expect "$($d.attemptCount)/$(@($d.schedules).Count)/$(@($d.items).Count)" '35/2/6' 'lượt được tính (30 sA + 5 sB; sC chưa công bố, lượt hủy và người ngoài bị loại), 6 câu'
    $i1 = @($d.items | Where-Object { $_.questionId -eq $q1 })[0]; $i2 = @($d.items | Where-Object { $_.questionId -eq $q2 })[0]
    $i6 = @($d.items | Where-Object { $_.questionId -eq $q6 })[0]
    Expect "$($i1.answers)/$([decimal]$i1.p)/$($i1.lowData)/$($i1.groupSize)" '30/0.5/False/8' 'q1 p = 0,5; nhóm 27% = 8'
    if (-not ([decimal]$i1.discrimination -gt 0.3 -and [decimal]$i1.indexD -gt 0.5)) { throw "q1 discrimination r=$($i1.discrimination) D=$($i1.indexD)" }
    if (-not ([decimal]$i1.pLow -lt 0.5 -and [decimal]$i1.pHigh -gt 0.5)) { throw 'q1 Wilson interval' }
    Expect ((@($i1.distractors | ForEach-Object { "$($_.content):$($_.count):$($_.ineffective)" })) -join ',') "D1-${tag}:15:False,D2-${tag}:0:True,D3-${tag}:0:True" 'q1 distractors (chỉ phương án sai)'
    Expect (@($i1.flags) -join ',') 'ineffectiveDistractor' 'q1 flags'
    if (-not ([decimal]$i2.discrimination -lt 0 -and @($i2.flags) -contains 'suspectKey' -and @($i2.flags) -contains 'weakDiscrimination')) { throw "q2 flags: $(@($i2.flags) -join ',')" }
    if (@($d.items[0].flags) -notcontains 'suspectKey') { throw 'suspectKey items sorted first' }
    Expect "$($i6.answers)/$($i6.lowData)/$(@($i6.flags) -contains 'lowData')" '5/True/True' 'q6 ít dữ liệu'
    if ($r.text -match [regex]::Escape("OK-$tag") -or $r.text -match '"isCorrect"|snapshotJson|selectedAnswer') { throw 'Item analysis leaked correct answer / raw data' }
    Pass 'p + Wilson, r, D, phương án nhiễu, cờ; không lộ đáp án đúng'

    $one = Call 'GET' "${url}?scheduleId=$sB" $tokenA
    Expect "$($one.status)/$($one.body.data.scheduleId)/$(@($one.body.data.items).Count)/$($one.body.data.items[0].questionId)" "200/$sB/1/$q6" 'lọc một lịch'
    $bad = Call 'GET' "${url}?scheduleId=$sC" $tokenA
    Expect "$($bad.status)/$($bad.body.message)" '404/SCHEDULE_NOT_COUNTED' 'lịch chưa công bố'
    Pass 'scheduleId'

    Write-Output '== Thống kê câu trong ngân hàng'
    $s = Call 'GET' "/web/questions/$q1/statistics" $adminToken
    Expect $s.status 200 'admin statistics'
    # Mọi lượt thi chưa hủy chứa câu: 30 (lớp) + người ngoài + sC = 32; lượt hủy bị loại
    Expect "$($s.body.data.attemptCount)/$($s.body.data.item.answers)/$($s.body.data.scheduleCount)" '32/32/2' 'q1 trên mọi lượt thi'
    if ($s.text -match [regex]::Escape("OK-$tag") -or $s.text -match '"isCorrect"') { throw 'Statistics leaked correct answer' }
    Pass 'thống kê câu (mọi lớp, bỏ lượt hủy)'

    Write-Output '== Thành thạo theo tag (lớp) + học viên'
    $rep = Call 'GET' "/web/teacher/classes/$class/analysis" $tokenA
    $t = @($rep.body.data.tags | Where-Object { $_.tagId -eq $tagId })[0]
    Expect "$($t.answers)/$($t.studentCount)/$([decimal]$t.mastery.mean)/$($t.mastery.level)/$($t.weakCount)" '30/30/50/needsImprovement/0' 'tag của lớp: Beta gộp, mỗi học viên 1 câu → không ai đủ dữ liệu để "Yếu"'
    if (-not ([decimal]$t.mastery.low -lt 40 -and [decimal]$t.mastery.high -gt 60 -and [decimal]$t.mastery.effectiveN -ge 29.8)) { throw "tag interval $($t.mastery | ConvertTo-Json -Compress)" }
    Expect "$($rep.body.data.mastery.halfLifeDays)" '30' 'mastery config'
    $stu = Call 'GET' "/web/student/analysis?subjectId=$subject" $studentToken
    $st = @($stu.body.data.tags | Where-Object { $_.tagId -eq $tagId })[0]
    Expect "$($st.stats.total)/$($st.stats.level)/$($st.stats.mastery.level)/$($st.stats.mastery.uncertain)" '1/insufficient/insufficient/True' 'học viên: 1 câu → chưa đủ dữ liệu, chưa chắc chắn'
    if (-not ($null -ne $stu.body.data.totals.mastery.mean -and $null -ne $stu.body.data.thresholds.halfLifeDays)) { throw 'student totals.mastery / thresholds' }
    Pass 'tags.mastery + student mastery'

    Write-Output '== Excel'
    $x = Invoke-WebRequest "$BaseUrl/web/teacher/classes/$class/report.xlsx" -Headers @{ Authorization = "Bearer $tokenA" } -SkipCertificateCheck
    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($x.Content))
    $wb = [IO.StreamReader]::new($zip.GetEntry('xl/workbook.xml').Open()).ReadToEnd()
    $names = @(([xml]$wb).GetElementsByTagName('sheet') | ForEach-Object { $_.GetAttribute('name') })
    Expect ($names -join '|') 'Xếp hạng lớp|Theo chương|Câu hay sai|Thông tin|Theo tag|Chất lượng câu hỏi|Hiểu sai thường gặp' 'sheet names (T24: +1)'
    $all = ($zip.Entries | ForEach-Object { [IO.StreamReader]::new($_.Open()).ReadToEnd() }) -join "`n"
    if ($all -notmatch 'Có thể sai đáp án' -or $all -match [regex]::Escape("OK-$tag")) { throw 'xlsx quality sheet content / leak' }
    Pass '7 sheet, cờ tiếng Việt, không lộ đáp án đúng'
    Write-Output "TOBE_T22_ITEM_ANALYSIS_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    if ($exam -gt 0) { Sql "DELETE dbo.QuestionOutcomes WHERE SourceId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam);
      DELETE dbo.ExamSchedules WHERE ExamId=$exam; DELETE dbo.ExamDetails WHERE ExamId=$exam; DELETE dbo.Exams WHERE Id=$exam;" | Out-Null }
    if ($class -gt 0) { Sql "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" | Out-Null }
    if ($subject -gt 0) { Sql "DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" | Out-Null }
    if ($tagId -gt 0) { Sql "DELETE dbo.Tags WHERE Id=$tagId;" | Out-Null }
    $users = (@($seed, $teacherA, $teacherB, $admin, $outsider) + $clones | ForEach-Object { "'$_'" }) -join ','
    Sql "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);
      DELETE dbo.Logs WHERE ActorUserId IN ($users);
      DELETE dbo.RefreshTokens WHERE UserId IN ($users); DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users);
      DELETE dbo.Users WHERE Id IN ($users) OR Email=N't22seed$tag@example.invalid';" | Out-Null
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
