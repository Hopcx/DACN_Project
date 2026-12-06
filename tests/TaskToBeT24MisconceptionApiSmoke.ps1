# To-be T24 - Hieu sai theo phuong an: danh muc /web/misconceptions, lien ket /web/questions/{id}/answer-misconceptions,
#   goi y khi xem lai bai thi / kiem tra luyen tap, bao cao lop /web/teacher/classes/{id}/misconceptions, ten hieu sai o
#   phuong an nhieu (item-analysis), sheet Excel thu 7, goi y ly do o so loi, "Hieu sai cua ban", luyen theo hieu sai, mang lien ket khi sua cau.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development) trỏ vào DB bản sao đã áp migration T24. Chỉ ghi bản sao; dọn trong finally.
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
function CloneUser([Guid]$id, [int]$level, [string]$name, [Guid]$seed) {
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T24 $name',N't24$name$tag',N't24$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t24$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }

$seed = [Guid]::Empty; $teacher = [Guid]::NewGuid(); $editor = [Guid]::NewGuid(); $mail = $null
$clones = 1..5 | ForEach-Object { [Guid]::NewGuid() }
$subject = 0; $exam = 0; $class = 0
try {
    $email = "t24seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T24 s0'; userName = "t24seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $tokenT = LoginToken (CloneUser $teacher 3 'teacher' $seed)
    $editorEmail = CloneUser $editor 2 'editor' $seed
    Sql "INSERT dbo.UserPermissions(UserId,PermissionId) VALUES ('$editor',1),('$editor',2);" | Out-Null
    $tokenE = LoginToken $editorEmail
    for ($i = 0; $i -lt 5; $i++) { CloneUser $clones[$i] 4 "s$($i + 1)" $seed | Out-Null }

    # q1, q2 (một đáp án: OK / D1 / D2 / D3) nằm trong đề; q5 chưa dùng (OK / X / Y) để thử mang liên kết khi sửa.
    # sA (đã kết thúc, công bố): S1..S5 — q1: S1,S2,S3 chọn D1, S4 chọn D2, S5 đúng; q2: S1 chọn D1, còn lại đúng.
    # sC (chưa công bố): S1 làm q1. sLive (đang mở): S0 làm thật qua API.
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$editor';
INSERT dbo.Subjects(Name,Status) VALUES (N'T24 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T24 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
DECLARE @QT TABLE(N int, QId int, OkId int, D1Id int, D2Id int, D3Id int);
DECLARE @n int=1, @q int;
WHILE @n <= 2 BEGIN
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId)
  VALUES (CONCAT(N'T24 $tag cau q',@n),SYSUTCDATETIME(),1,@s,2,@c1,1);
  SET @q=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK-$tag',1,1);
  INSERT @QT(N,QId,OkId) VALUES (@n,@q,SCOPE_IDENTITY());
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D1-$tag',0,1); UPDATE @QT SET D1Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D2-$tag',0,1); UPDATE @QT SET D2Id=SCOPE_IDENTITY() WHERE N=@n;
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'D3-$tag',0,1); UPDATE @QT SET D3Id=SCOPE_IDENTITY() WHERE N=@n;
  SET @n+=1;
END
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T24 $tag cau q5',SYSUTCDATETIME(),1,@s,2,@c1,1);
DECLARE @q5 int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q5,N'OK',1,1),(@q5,N'X',0,1),(@q5,N'Y',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T24 de $tag',@s,2,3,1,2,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T24',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) SELECT @v,QId,1 FROM @QT;
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T24 $tag',N'T24-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1),$((($clones | ForEach-Object { "(@class,'$_',1)" }) -join ','));
DECLARE @past datetime2=DATEADD(hour,-3,SYSUTCDATETIME()), @ended datetime2=DATEADD(hour,-1,SYSUTCDATETIME());
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES (@e,N'T24 sA',@past,@ended,1,1),(@e,N'T24 sC',@past,@ended,1,1),
  (@e,N'T24 sLive',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e;
DECLARE @ST TABLE(K nvarchar(8), Id int);
INSERT @ST SELECT REPLACE(Title,N'T24 ',N''),Id FROM dbo.ExamSchedules WHERE ExamId=@e;
DECLARE @snap nvarchar(max)=(SELECT 8 AS version, (SELECT 1 AS point, q.QId AS sourceQuestionId, 2 AS questionTypeId,
  (SELECT x.Id AS sourceAnswerId, CAST(x.Ok AS bit) AS isCorrect FROM (VALUES (q.OkId,1),(q.D1Id,0),(q.D2Id,0),(q.D3Id,0)) x(Id,Ok) FOR JSON PATH) AS options
  FROM @QT q ORDER BY q.N FOR JSON PATH) AS questions FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @A TABLE(K nvarchar(10), U uniqueidentifier, S nvarchar(5), Total int, Id uniqueidentifier DEFAULT NEWID());
INSERT @A(K,U,S,Total) VALUES ('A1','$($clones[0])','sA',0),('A2','$($clones[1])','sA',1),('A3','$($clones[2])','sA',1),
  ('A4','$($clones[3])','sA',1),('A5','$($clones[4])','sA',2),('C1','$($clones[0])','sC',0);
INSERT dbo.ExamAttempts(Id,UserId,ExamScheduleId,ExamId,ExamDetailId,StartedAtUtc,DeadlineUtc,FinishedAtUtc,State,Revision,SnapshotJson,DraftJson,PassMark,AllowViewResult)
SELECT a.Id,a.U,s.Id,@e,@v,@past,DATEADD(minute,30,@past),DATEADD(minute,20,@past),N'submitted',0,@snap,N'[]',1,CASE WHEN a.S=N'sC' THEN 0 ELSE 1 END
FROM @A a JOIN @ST s ON s.K=a.S;
INSERT dbo.ExamAttemptSubmissions(ExamAttemptId,SubmittedAtUtc,TimeTakenSeconds,TotalMark,IsPassed,AnswersJson)
SELECT Id,DATEADD(minute,20,@past),60,Total,CASE WHEN Total>=1 THEN 1 ELSE 0 END,N'[]' FROM @A;
DECLARE @O TABLE(K nvarchar(10), N int, Pick nvarchar(3));
INSERT @O VALUES ('A1',1,'d1'),('A1',2,'d1'),('A2',1,'d1'),('A2',2,'ok'),('A3',1,'d1'),('A3',2,'ok'),('A4',1,'d2'),('A4',2,'ok'),('A5',1,'ok'),('A5',2,'ok'),('C1',1,'d2');
INSERT dbo.QuestionOutcomes(SourceKind,SourceId,SnapshotQuestionId,UserId,SubjectId,ExamScheduleId,SourceQuestionId,ChapterId,TagIdsJson,IsCorrect,ScoreFraction,IsAnswered,SelectedAnswerIdsJson,FinishedAtUtc,ClassificationSource)
SELECT N'exam',a.Id,NEWID(),a.U,@s,s.Id,q.QId,@c1,N'[]',CASE WHEN o.Pick='ok' THEN 1 ELSE 0 END,CASE WHEN o.Pick='ok' THEN 1 ELSE 0 END,1,
  CONCAT('[',CASE o.Pick WHEN 'ok' THEN q.OkId WHEN 'd1' THEN q.D1Id ELSE q.D2Id END,']'),DATEADD(minute,20,@past),N'snapshot'
FROM @O o JOIN @A a ON a.K=o.K JOIN @ST s ON s.K=a.S JOIN @QT q ON q.N=o.N;
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@c1,'|',@q5,'|',(SELECT Id FROM @ST WHERE K=N'sA'),'|',(SELECT Id FROM @ST WHERE K=N'sC'),'|',(SELECT Id FROM @ST WHERE K=N'sLive'),'|',
  (SELECT CONCAT(QId,',',OkId,',',D1Id,',',D2Id,',',D3Id) FROM @QT WHERE N=1),'|',(SELECT CONCAT(QId,',',OkId,',',D1Id,',',D2Id,',',D3Id) FROM @QT WHERE N=2));
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $chapter = [int]$p[3]; $q5 = [int]$p[4]
    $sA = [int]$p[5]; $sC = [int]$p[6]; $sLive = [int]$p[7]
    $a1 = $p[8].Split(',') | ForEach-Object { [int]$_ }; $a2 = $p[9].Split(',') | ForEach-Object { [int]$_ }
    $q1 = $a1[0]; $q2 = $a2[0]

    Write-Output '== Quyền danh mục'
    $list = "/web/misconceptions?subjectId=$subject"
    Expect (Call 'GET' $list).status 401 'anonymous'
    Expect (Call 'GET' $list $tokenS).status 403 'student'
    Expect (Call 'GET' $list $tokenT).status 403 'teacher without question permission'
    Expect (Call 'GET' "/web/questions/$q1/answer-misconceptions" $tokenS).status 403 'student links'
    Expect (Call 'GET' $list $tokenE).status 200 'editor (permission 2)'
    Pass '401 / 403 / 200'

    Write-Output '== Danh mục: tạo, trùng tên, sửa'
    $nameA = "Hieu sai A $tag"; $nameB = "Hieu sai B $tag"
    $m1r = Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; chapterId = $chapter; name = $nameA; description = 'Nham A voi B' }
    Expect $m1r.status 201 'create M1'; $m1 = [int]$m1r.body.data.id
    Expect (Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; name = "  HIEU SAI a $tag " }).status 409 'duplicate after normalize'
    Expect (Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; name = '' }).status 400 'empty name'
    Expect (Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; name = 'x' * 201 }).status 400 'name too long'
    $m2 = [int](Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; name = $nameB }).body.data.id
    $m3 = [int](Call 'POST' '/web/misconceptions' $tokenE @{ subjectId = $subject; name = "Hieu sai C $tag" }).body.data.id
    $upd = Call 'PUT' "/web/misconceptions/$m2" $tokenE @{ subjectId = $subject; name = $nameB; description = 'Mo ta B' }
    Expect "$($upd.status)|$($upd.body.data.description)" '200|Mo ta B' 'update M2'
    Expect (Call 'PUT' "/web/misconceptions/$m2" $tokenE @{ subjectId = 2147483000; name = $nameB }).status 400 'subject immutable'
    $all = @((Call 'GET' $list $tokenE).body.data)
    Expect "$($all.Count)|$(@($all | Where-Object id -eq $m1)[0].chapterName)" "3|T24 C1 $tag" 'list 3, chapter name'
    Pass 'tạo 201, trùng 409, rỗng/dài 400, sửa 200, không đổi môn'

    Write-Output '== Liên kết phương án sai (câu đã dùng trong đề vẫn sửa được)'
    $bad = Call 'PUT' "/web/questions/$q1/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $a1[1]; misconceptionId = $m1 }) }
    Expect $bad.status 400 'correct option rejected'
    Expect (Call 'PUT' "/web/questions/$q1/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $a2[2]; misconceptionId = $m1 }) }).status 400 'option of other question'
    $set = Call 'PUT' "/web/questions/$q1/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $a1[2]; misconceptionId = $m1 }, @{ answerId = $a1[3]; misconceptionId = $m2 }) }
    Expect "$($set.status)|$($set.body.data.usedInExam)|$($set.body.data.linkableType)" '200|True|True' 'set q1 links'
    Expect ((@($set.body.data.options | ForEach-Object { "$($_.misconceptionId)" })) -join ',') ",$m1,$m2," 'q1 options OK/D1/D2/D3'
    Expect (Call 'PUT' "/web/questions/$q2/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $a2[2]; misconceptionId = $m1 }) }).status 200 'set q2 link'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'question.misconceptions';") '2' 'audit per change'
    Pass 'đáp án đúng/khác câu → 400; câu đã dùng sửa được; audit'

    Write-Output '== Làm bài thật: không lộ hiểu sai khi làm; xem lại có gợi ý'
    $start = Call 'POST' "/web/exam-schedules/$sLive/attempts" $tokenS
    Expect $start.status 200 'start'
    if ($start.text -match '(?i)misconception') { throw 'Attempt DTO leaked misconception' }
    $attempt = $start.body.data.attemptId
    $qs = @($start.body.data.questions)
    $answers = @($qs | ForEach-Object {
        $pick = if ($_.content -like '*q1') { "D1-$tag" } else { "OK-$tag" }
        @{ questionId = $_.id; selectedAnswerIds = @(@($_.options | Where-Object content -eq $pick)[0].id) } })
    $save = Call 'PUT' "/web/attempts/$attempt/answers" $tokenS @{ revision = $start.body.data.revision; answers = $answers }
    Expect $save.status 200 'save'
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $tokenS @{ revision = $save.body.data.revision }).status 200 'submit'
    Sql "UPDATE dbo.ExamSchedules SET EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$sLive;" | Out-Null
    $review = Call 'GET' "/web/attempts/$attempt/review" $tokenS
    Expect $review.status 200 'review'
    $rq1 = @($review.body.data.questions | Where-Object { $_.content -like '*q1' })[0]; $rq2 = @($review.body.data.questions | Where-Object { $_.content -like '*q2' })[0]
    $hinted = @($rq1.options | Where-Object { $null -ne $_.misconception })
    Expect "$($hinted.Count)|$($hinted[0].content)|$($hinted[0].misconception.name)|$($hinted[0].misconception.description)" "1|D1-$tag|$nameA|Nham A voi B" 'hint only on selected wrong option'
    Expect @($rq2.options | Where-Object { $null -ne $_.misconception }).Count 0 'q2 answered right → no hint'
    Pass 'DTO làm bài không có hiểu sai; xem lại: chỉ phương án sai đã chọn'

    Write-Output '== Hiểu sai thường gặp của lớp'
    $url = "/web/teacher/classes/$class/misconceptions"
    Expect (Call 'GET' $url $tokenS).status 403 'student'
    $r = Call 'GET' $url $tokenT
    Expect $r.status 200 'teacher'; $d = $r.body.data
    # S0 (thật) + S1..S5 (sA) = 6 học viên có làm câu liên kết; M1: S0,S1,S2,S3 (S1 chọn 2 lần) ; M2: S4; M3 không có lượt
    $i1 = @($d.items | Where-Object id -eq $m1)[0]; $i2 = @($d.items | Where-Object id -eq $m2)[0]
    Expect "$($d.attemptCount)|$($i1.studentCount)|$($i1.exposedStudents)|$($i1.rate)|$($i1.picks)" '6|4|6|66.7|5' 'M1 class numbers'
    Expect "$($i2.studentCount)|$($i2.rate)|$($i2.picks)" '1|16.7|1' 'M2'
    Expect "$($d.items[0].id)" "$m1" 'sorted by studentCount'
    $o1 = @($i1.options | Where-Object questionId -eq $q1)[0]
    Expect "$(@($i1.options).Count)|$($o1.answerContent)|$($o1.picks)" "2|D1-$tag|4" 'M1 options'
    Expect @($i1.students).Count 4 'M1 students'
    $one = (Call 'GET' "${url}?scheduleId=$sA" $tokenT).body.data
    $j1 = @($one.items | Where-Object id -eq $m1)[0]
    Expect "$($one.scheduleId)|$($j1.studentCount)|$($j1.exposedStudents)|$($j1.rate)|$($j1.picks)" "$sA|3|5|60|4" 'scheduleId filter'
    $nc = Call 'GET' "${url}?scheduleId=$sC" $tokenT
    Expect "$($nc.status)|$($nc.body.message)" '404|SCHEDULE_NOT_COUNTED' 'unpublished schedule'
    if ($r.text -match [regex]::Escape("OK-$tag")) { throw 'class misconceptions leaked correct answer' }
    Pass 'số học viên mắc / có làm câu liên quan / tỉ lệ / lượt chọn; lọc lịch; lịch chưa công bố 404'

    Write-Output '== Phương án nhiễu mang tên hiểu sai (item-analysis) + Excel'
    $ia = (Call 'GET' "/web/teacher/classes/$class/item-analysis" $tokenT).body.data
    $dq1 = @(@($ia.items | Where-Object questionId -eq $q1)[0].distractors)
    Expect ((@($dq1 | ForEach-Object { "$($_.content)=$($_.misconceptionName)" })) -join ',') "D1-$tag=$nameA,D2-$tag=$nameB,D3-$tag=" 'distractor misconception names'
    $x = Invoke-WebRequest "$BaseUrl/web/teacher/classes/$class/report.xlsx" -Headers @{ Authorization = "Bearer $tokenT" } -SkipCertificateCheck
    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($x.Content))
    $wb = [IO.StreamReader]::new($zip.GetEntry('xl/workbook.xml').Open()).ReadToEnd()
    $names = @(([xml]$wb).GetElementsByTagName('sheet') | ForEach-Object { $_.GetAttribute('name') })
    Expect "$($names.Count)|$($names[6])" '7|Hiểu sai thường gặp' 'xlsx sheet 7'
    $allXml = ($zip.Entries | ForEach-Object { [IO.StreamReader]::new($_.Open()).ReadToEnd() }) -join "`n"
    if ($allXml -notmatch [regex]::Escape($nameA) -or $allXml -notmatch [regex]::Escape("[hiểu sai: $nameA]")) { throw 'xlsx misconception content' }
    if ($allXml -match [regex]::Escape("OK-$tag")) { throw 'xlsx leaked correct answer' }
    Pass 'distractor.misconceptionName; Excel 7 sheet, cột hiểu sai + ghi chú ở chất lượng câu'

    Write-Output '== Sổ lỗi: gợi ý lý do; Hiểu sai của bạn'
    $nb = Call 'GET' "/web/student/review/notebook?subjectId=$subject" $tokenS
    Expect $nb.status 200 'notebook'
    $n1 = @($nb.body.data.items | Where-Object questionId -eq $q1)[0]
    Expect "$($n1.misconceptionName)|$($n1.suggestedReasonCode)|$($n1.reasonCode)" "$nameA|misconception|" 'notebook list suggestion'
    $det = (Call 'GET' "/web/student/review/notebook/$q1" $tokenS).body.data.card
    Expect "$($det.lastMisconception.id)|$($det.lastMisconception.name)|$($det.suggestedReasonCode)" "$m1|$nameA|misconception" 'notebook detail'
    $an = Call 'GET' "/web/student/analysis?subjectId=$subject" $tokenS
    $mine = @($an.body.data.misconceptions)
    Expect "$($an.status)|$($mine.Count)|$($mine[0].id)|$($mine[0].count)|$($mine[0].questionCount)|$($mine[0].chapterName)" "200|1|$m1|1|1|T24 C1 $tag" 'student misconceptions'
    Pass 'sổ lỗi suggestedReasonCode + lastMisconception; analysis.misconceptions'

    Write-Output '== Luyện theo hiểu sai; gợi ý khi kiểm tra từng câu'
    Expect (Call 'POST' '/web/student/practice/misconception' $tokenS @{ subjectId = 2147483000; misconceptionId = $m1 }).status 403 'foreign subject'
    Expect (Call 'POST' '/web/student/practice/misconception' $tokenS @{ subjectId = $subject; misconceptionId = 2147483000 }).status 404 'unknown misconception'
    Expect (Call 'POST' '/web/student/practice/misconception' $tokenS @{ subjectId = $subject; misconceptionId = $m3 }).status 409 'no linked question'
    $pr = Call 'POST' '/web/student/practice/misconception' $tokenS @{ subjectId = $subject; misconceptionId = $m1 }
    Expect "$($pr.status)|$($pr.body.data.revealMode)|$(@($pr.body.data.questions).Count)" '201|perQuestion|2' 'practice q1 + q2'
    Expect (Sql "SELECT JSON_VALUE(CriteriaJson,'$.misconceptionId') FROM dbo.PracticeSessions WHERE Id='$($pr.body.data.id)';") "$m1" 'criteria misconceptionId'
    $pq = @($pr.body.data.questions)[0]
    $wrong = @($pq.options | Where-Object content -eq "D1-$tag")[0].id
    $chk = Call 'POST' "/web/student/practice/$($pr.body.data.id)/questions/$($pq.id)/check" $tokenS @{ revision = $pr.body.data.revision; selectedAnswerIds = @($wrong) }
    $h = @($chk.body.data.result.misconceptions)
    Expect "$($chk.status)|$($h.Count)|$($h[0].optionId)|$($h[0].name)" "200|1|$wrong|$nameA" 'check hint'
    Pass '403 / 404 / 409; tạo phiên 201 (kiểm tra từng câu); kiểm tra trả gợi ý'

    Write-Output '== Sửa câu chưa dùng: mang liên kết theo nội dung phương án sai'
    $x5 = [int](Sql "SELECT Id FROM dbo.Answers WHERE QuestionId=$q5 AND Content=N'X';")
    Expect (Call 'PUT' "/web/questions/$q5/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $x5; misconceptionId = $m1 }) }).status 200 'link q5 X'
    $edit = Call 'PUT' "/web/questions/$q5" $tokenE @{ content = "T24 $tag cau q5 sua"; status = 1; subjectId = $subject; questionTypeId = 2; questionLevelId = 1; chapterId = $chapter
        answers = @(@{ content = 'OK'; isCorrect = $true }, @{ content = 'X'; isCorrect = $false }, @{ content = 'Z'; isCorrect = $false }) }
    Expect $edit.status 200 'edit q5'
    $after = (Call 'GET' "/web/questions/$q5/answer-misconceptions" $tokenE).body.data
    Expect ((@($after.options | ForEach-Object { "$($_.content)=$($_.misconceptionId)" })) -join ',') "OK=,X=$m1,Z=" 'link carried to new X'
    # Review T24 #1: đổi hiểu sai của một phương án = sửa tại chỗ trong một transaction; audit +1 / −1
    $newX = [int](@($after.options | Where-Object content -eq 'X')[0].answerId)
    $swap = Call 'PUT' "/web/questions/$q5/answer-misconceptions" $tokenE @{ links = @(@{ answerId = $newX; misconceptionId = $m2 }) }
    Expect "$($swap.status)|$(@($swap.body.data.options | Where-Object content -eq 'X')[0].misconceptionId)" "200|$m2" 'swap X → M2 in place'
    Expect (Sql "SELECT TOP 1 CASE WHEN Description LIKE N'%+1 / %1%' THEN 'ok' ELSE Description END FROM dbo.Logs WHERE ActorUserId='$editor' AND Action=N'question.misconceptions' AND EntityId=N'$q5' ORDER BY Id DESC;") 'ok' 'swap audit +1/-1'
    Pass 'liên kết theo nội dung phương án sai sau khi sửa; đổi hiểu sai tại chỗ'

    Write-Output '== Xóa: chưa dùng → xóa hẳn; đang dùng → ẩn'
    $del3 = Call 'DELETE' "/web/misconceptions/$m3" $tokenE
    Expect "$($del3.status)|$($del3.body.data)" '200|deleted' 'M3 deleted'
    $del2 = Call 'DELETE' "/web/misconceptions/$m2" $tokenE
    Expect "$($del2.status)|$($del2.body.data)" '200|hidden' 'M2 hidden (linked)'
    Expect (Sql "SELECT CONCAT((SELECT COUNT(*) FROM dbo.Misconceptions WHERE Id=$m3),'|',(SELECT Status FROM dbo.Misconceptions WHERE Id=$m2));") '0|255' 'db state'
    Expect @((Call 'GET' $list $tokenE).body.data).Count 1 'hidden excluded from list'
    $hid = @((Call 'GET' $url $tokenT).body.data.items | Where-Object id -eq $m2)[0]
    Expect "$($hid.hidden)" 'True' 'class report marks hidden'
    Pass 'xóa / ẩn'
    Write-Output "TOBE_T24_MISCONCEPTION_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $teacher, $editor) + $clones | ForEach-Object { "'$_'" }) -join ','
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
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't24seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
