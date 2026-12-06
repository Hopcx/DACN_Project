param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# To-be T23: Sổ lỗi sai + ôn tập FSRS-6 + CBM.
# - CBM: thiếu độ chắc chắn → 400; điểm LAPT (+1/+2/+3, 0/−2/−6, bỏ trống 0); thi thử không nhận CBM; QuestionOutcomes.Confidence.
# - Sai/bỏ trống → thẻ + vào sổ (rất chắc mà sai → gợi ý "hiểu sai khái niệm"); đúng mà chưa có thẻ → không tạo thẻ.
# - Ôn tập: chưa đến hạn → 409, "ôn trước" tạo phiên Kind review; đúng 2 ngày khác nhau → rời sổ.
# - Bài thi chỉ vào sổ sau khi đủ điều kiện xem lại (lịch kết thúc); thêm tay câu từ bài thi; lọc lý do/nguồn; sửa/bỏ; ẩn câu.
# - Chỉ chủ thẻ; học viên ngoài lớp bị chặn; DTO làm bài không lộ đáp án.
# Chạy từ thư mục gốc DACN_Project. Dữ liệu theo tag, dọn trong finally.
$ErrorActionPreference = 'Stop'
if ($Database -ne 'ProjectDACN_Task04Task09_Test') { throw 'Only the named clone is writable.' }
function Sql([string]$query) {
    $output = sqlcmd -S . -d $Database -E -No -C -b -I -W -h -1 -f 65001 -Q "SET NOCOUNT ON; IF DB_NAME() <> N'$Database' THROW 51171, 'Wrong database', 1; $query"
    if ($LASTEXITCODE -ne 0) { throw "SQL failed: $($output -join ' ')" }
    return ($output | Out-String).Trim()
}
$tag = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$email = "t23qa$tag@example.invalid"
$password = 'Qa7' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(12)).ToLowerInvariant()
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
$csrf = (Invoke-RestMethod "$BaseUrl/web/auth/csrf" -WebSession $session -SkipCertificateCheck).data.csrfToken
function Auth([string]$route, $body) {
    for ($i = 0; $i -lt 5; $i++) {
        $r = Invoke-WebRequest "$BaseUrl/web/auth/$route" -Method Post -WebSession $session -SkipCertificateCheck -SkipHttpErrorCheck `
            -Headers @{ Origin = 'https://localhost:5173'; 'X-CSRF-TOKEN' = $csrf } -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress)
        if ([int]$r.StatusCode -ne 429) { return @{ status = [int]$r.StatusCode; body = ($r.Content | ConvertFrom-Json) } }
        Start-Sleep -Seconds 15
    }
    throw 'Auth rate limit persisted.'
}
function Call([string]$method, [string]$url, [string]$token, $body = $null) {
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true; Headers = @{} }
    if ($token) { $p.Headers.Authorization = "Bearer $token" }
    if ($null -ne $body) { $p.ContentType = 'application/json'; $p.Body = ($body | ConvertTo-Json -Compress -Depth 8) }
    $r = Invoke-WebRequest @p
    return @{ status = [int]$r.StatusCode; raw = [string]$r.Content; body = if ($r.Content) { $r.Content | ConvertFrom-Json } else { $null } }
}
function Expect($actual, $expected, [string]$case) { if ("$actual" -cne "$expected") { throw "$case expected '$expected', got '$actual'" } }
function Pass([string]$case) { Write-Output "  PASS $case" }
function NoLeak($response, [string]$case) {
    foreach ($needle in 'isCorrect', 'explanation', "EXPL-$tag", 'correctAnswerIds') {
        if ($response.raw -match [regex]::Escape($needle)) { throw "$case lộ '$needle'." }
    }
}
function N($question) { [regex]::Match($question.content, 'n(\d)').Groups[1].Value }
function Q($questions, [string]$n) { @($questions | Where-Object { (N $_) -eq $n })[0] }
function Opt($question, [string]$text) { @($question.options | Where-Object { $_.content -eq $text })[0].id }
function Card([string]$n, [string]$cols) {
    Sql "SELECT CONCAT_WS('|',$cols,NULL) FROM dbo.ReviewCards c JOIN dbo.Questions q ON q.Id=c.SourceQuestionId WHERE c.UserId='$student' AND q.Content=N'T23 $tag n$n';"
}
$practice = '/web/student/practice'; $review = '/web/student/review'

$student = [Guid]::Empty; $other = [Guid]::NewGuid(); $exam = 0; $subject = 0; $mail = $null
try {
    Expect (Auth 'register' @{ fullName = 'T23 Học viên'; userName = "t23qa$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    $match = [regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)')
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString($match.Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $student = [Guid]$login.body.data.userId; $token = [string]$login.body.data.accessToken

    # Môn riêng 4 câu loại 2 (OK đúng / NO sai) có lời giải; đề 2 câu (n2, n3), lịch đang mở; lớp đã duyệt. Học viên khác ngoài lớp.
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$student';
INSERT dbo.Subjects(Name,Status) VALUES (N'T23 môn $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T23 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T23 đề $tag',@s,2,1,1,2,1,30,1); DECLARE @exam int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@exam,N'T23',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @v int=SCOPE_IDENTITY(), @i int=1, @q int;
WHILE @i <= 4 BEGIN
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,Explanation)
  VALUES (CONCAT(N'T23 $tag n',@i),SYSUTCDATETIME(),1,@s,2,@c1,CONCAT(N'EXPL-$tag n',@i));
  SET @q=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK',1,1),(@q,N'NO',0,1);
  IF @i IN (2,3) INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES(@v,@q,1);
  SET @i+=1;
END
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T23 $tag',N'T23-$tag',5,@user,@s,1);
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES(SCOPE_IDENTITY(),@user,1);
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES(@exam,N'T23 lịch',DATEADD(minute,-1,SYSUTCDATETIME()),DATEADD(minute,30,SYSUTCDATETIME()),1,1);
DECLARE @schedule int=SCOPE_IDENTITY();
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT Id,@schedule FROM dbo.Classes WHERE ClassCode=N'T23-$tag';
INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
SELECT '$other',N'T23 Khác',N't23other$tag',N't23other$tag@example.invalid',PasswordHash,4,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id=@user;
COMMIT;
SELECT CONCAT(@s,',',@exam,',',@schedule);
"@
    $p = $ids.Split(','); $subject = [int]$p[0]; $exam = [int]$p[1]; $schedule = [int]$p[2]
    $otherToken = [string](Auth 'login' @{ keyword = "t23other$tag@example.invalid"; password = $password }).body.data.accessToken

    Write-Output '== Quyền'
    Expect (Call 'GET' "$review/overview" $null).status 401 'anonymous overview'
    $o0 = Call 'GET' "$review/overview" $token
    Expect $o0.status 200 'overview'
    $s0 = @($o0.body.data.subjects | Where-Object { $_.id -eq $subject })[0]
    Expect "$($s0.cardCount)|$($s0.notebookCount)|$($s0.dueCount)|$(@($s0.forecast).Count)|$($o0.body.data.sessionCards)" '0|0|0|7|20' 'empty overview'
    Expect @($o0.body.data.reasons).Count 5 'reasons'
    Expect @((Call 'GET' "$review/overview" $otherToken).body.data.subjects | Where-Object { $_.id -eq $subject }).Count 0 'other student does not see subject'
    $forbidden = Call 'POST' "$practice/review" $otherToken @{ subjectId = $subject; ahead = $true }
    Expect "$($forbidden.status)|$($forbidden.body.message)" '403|PRACTICE_SUBJECT_FORBIDDEN' 'other student cannot review subject'
    Expect (Call 'GET' "$review/notebook?pageSize=51" $token).status 400 'pageSize > 50'
    Expect (Call 'GET' "$review/notebook?reason=xyz" $token).status 400 'invalid reason filter'
    Expect (Call 'GET' "$review/notebook?source=mock" $token).status 400 'invalid source filter'
    Pass 'ẩn danh 401, học viên ngoài lớp không thấy/không ôn được môn, tham số lọc kiểm tra'

    Write-Output '== CBM ở luyện tập'
    $mockCbm = Call 'POST' $practice $token @{ subjectId = $subject; questionCount = 2; kind = 'mock'; durationMinutes = 5; cbm = $true }
    Expect $mockCbm.status 400 'mock rejects cbm'
    $pr = Call 'POST' $practice $token @{ subjectId = $subject; questionCount = 4; revealMode = 'perQuestion'; cbm = $true }
    Expect $pr.status 201 'create cbm practice'
    NoLeak $pr 'create cbm practice'
    Expect $pr.body.data.criteria.cbm $true 'criteria.cbm'
    $prId = $pr.body.data.id; $qs = @($pr.body.data.questions); $q1 = Q $qs '1'; $q2 = Q $qs '2'; $q3 = Q $qs '3'; $q4 = Q $qs '4'
    $noConf = Call 'POST' "$practice/$prId/questions/$($q1.id)/check" $token @{ revision = 0; selectedAnswerIds = @((Opt $q1 'NO')) }
    Expect "$($noConf.status)|$($noConf.body.message)" '400|CBM_CONFIDENCE_REQUIRED' 'check without confidence'
    Expect (Call 'POST' "$practice/$prId/questions/$($q1.id)/check" $token @{ revision = 0; selectedAnswerIds = @((Opt $q1 'NO')); confidence = 4 }).status 400 'confidence 4'
    $c1 = Call 'POST' "$practice/$prId/questions/$($q1.id)/check" $token @{ revision = 0; selectedAnswerIds = @((Opt $q1 'NO')); confidence = 3 }
    Expect "$($c1.status)|$($c1.body.data.result.isCorrect)" '200|False' 'check n1 wrong, very sure'
    $c2 = Call 'POST' "$practice/$prId/questions/$($q2.id)/check" $token @{ revision = $c1.body.data.revision; selectedAnswerIds = @((Opt $q2 'OK')); confidence = 2 }
    Expect "$($c2.status)|$($c2.body.data.result.isCorrect)" '200|True' 'check n2 right, fairly sure'
    $save = Call 'PUT' "$practice/$prId/answers" $token @{ revision = $c2.body.data.revision; answers = @(@{ questionId = $q3.id; selectedAnswerIds = @((Opt $q3 'OK')); confidence = 1 }) }
    Expect $save.status 200 'save n3 with confidence'
    Expect (@($save.body.data.answers | Where-Object { $_.questionId -eq $q1.id })[0].confidence) 3 'locked answer keeps confidence'
    Expect (@($save.body.data.answers | Where-Object { $_.questionId -eq $q3.id })[0].confidence) 1 'draft keeps confidence'
    $fin = Call 'POST' "$practice/$prId/finish" $token @{ revision = $save.body.data.revision }
    Expect $fin.status 200 'finish cbm practice'
    Expect "$($fin.body.data.correctCount)|$($fin.body.data.cbmScore)" '2|-3' 'CBM score −6 +2 +1 +0'
    Expect (Sql "SELECT STRING_AGG(CONCAT(RIGHT(q.Content,2),':',ISNULL(CAST(o.Confidence AS varchar(1)),'-')),',') WITHIN GROUP (ORDER BY q.Content)
      FROM dbo.QuestionOutcomes o JOIN dbo.Questions q ON q.Id=o.SourceQuestionId WHERE o.SourceId='$prId';") 'n1:3,n2:2,n3:1,n4:-' 'outcome confidence'
    $rv = Call 'GET' "$practice/$prId/review" $token
    Expect (@($rv.body.data.questions | Where-Object { $_.id -eq $q1.id })[0].confidence) 3 'review shows confidence'
    Pass 'thiếu/sai độ chắc chắn bị chặn, điểm CBM −3, outcome có Confidence, thi thử không nhận CBM'

    Write-Output '== Sai → vào sổ; đúng chưa có thẻ → bỏ qua'
    Expect (Card '1' 'c.InNotebook,c.Origin,c.ReasonCode,c.WrongCount,c.LastWrongSourceKind,c.Reps,c.Lapses') '1|wrong|misconception|1|practice|1|0' 'n1 card (thẻ mới: Again không tính lapse)'
    Expect (Card '4' 'c.InNotebook,c.Origin,ISNULL(c.ReasonCode,N''-''),c.WrongCount') '1|wrong|-|1' 'n4 blank → card'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ReviewCards WHERE UserId='$student';") '2' 'no card for correct n2/n3'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ReviewCardSources WHERE UserId='$student' AND SourceId='$prId' AND SourceKind='practice';") '1' 'source recorded once'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ReviewCards WHERE UserId='$student' AND DueAtUtc < DATEADD(hour,23,SYSUTCDATETIME());") '0' 'new cards due ≥ 1 day'
    $nb = Call 'GET' "$review/notebook?subjectId=$subject" $token
    Expect "$($nb.status)|$($nb.body.data.totalCount)" '200|2' 'notebook lists 2'
    if ($nb.raw -match [regex]::Escape("EXPL-$tag") -or $nb.raw -match 'isCorrect') { throw 'Danh sách sổ lộ đáp án/lời giải.' }
    Expect @($nb.body.data.chapters).Count 1 'chapter filter options'
    $n1Id = [int](Sql "SELECT Id FROM dbo.Questions WHERE Content=N'T23 $tag n1';"); $n4Id = [int](Sql "SELECT Id FROM dbo.Questions WHERE Content=N'T23 $tag n4';")
    $det = Call 'GET' "$review/notebook/$n1Id" $token
    Expect "$($det.status)|$($det.body.data.question.explanation)|$(@($det.body.data.question.options | Where-Object { $_.isCorrect }).content)" "200|EXPL-$tag n1|OK" 'detail has answer + explanation'
    Expect (Call 'GET' "$review/notebook/$n1Id" $otherToken).status 404 'other student detail'
    Pass 'n1 (rất chắc mà sai) gợi ý hiểu sai khái niệm, n4 bỏ trống vào sổ, câu đúng không tạo thẻ, chi tiết chỉ chủ thẻ'

    Write-Output '== Sửa lý do/ghi chú, lọc'
    Expect (Call 'PUT' "$review/notebook/$n4Id" $token @{ reasonCode = 'bad'; note = $null }).status 400 'invalid reason'
    Expect (Call 'PUT' "$review/notebook/$n4Id" $token @{ reasonCode = 'misread'; note = ('x' * 201) }).status 400 'note > 200'
    $up = Call 'PUT' "$review/notebook/$n4Id" $token @{ reasonCode = 'misread'; note = '  đọc kỹ đề  ' }
    Expect "$($up.status)|$($up.body.data.reasonCode)|$($up.body.data.note)" '200|misread|đọc kỹ đề' 'update reason + note'
    Expect (Call 'PUT' "$review/notebook/$n4Id" $otherToken @{ reasonCode = 'guess' }).status 404 'other student update'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject&reason=misread" $token).body.data.totalCount 1 'filter reason'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject&reason=none" $token).body.data.totalCount 0 'filter no reason'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject&source=practice" $token).body.data.totalCount 2 'filter practice'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject&source=exam" $token).body.data.totalCount 0 'filter exam'
    Pass 'lý do/ghi chú kiểm tra độ dài, cắt khoảng trắng; lọc theo lý do và nguồn'

    Write-Output '== Ôn tập FSRS'
    $none = Call 'POST' "$practice/review" $token @{ subjectId = $subject }
    Expect "$($none.status)|$($none.body.message)" '409|REVIEW_NOTHING_DUE' 'nothing due'
    $o1 = (Call 'GET' "$review/overview" $token).body.data.subjects | Where-Object { $_.id -eq $subject }
    Expect "$($o1.cardCount)|$($o1.notebookCount)|$($o1.dueCount)|$($o1.aheadCount)|$($o1.forecast[1])" '2|2|0|2|2' 'overview after practice (due tomorrow)'
    $ah = Call 'POST' "$practice/review" $token @{ subjectId = $subject; ahead = $true }
    Expect "$($ah.status)|$($ah.body.data.kind)|$($ah.body.data.revealMode)|$(@($ah.body.data.questions).Count)" '201|review|perQuestion|2' 'review ahead session'
    NoLeak $ah 'review session'
    $ahQ = @($ah.body.data.questions)
    $ahSave = Call 'PUT' "$practice/$($ah.body.data.id)/answers" $token @{ revision = 0; answers = @($ahQ | ForEach-Object { @{ questionId = $_.id; selectedAnswerIds = @((Opt $_ 'OK')) } }) }
    Expect $ahSave.status 200 'save review answers'
    Expect (Call 'POST' "$practice/$($ah.body.data.id)/finish" $token @{ revision = $ahSave.body.data.revision }).status 200 'finish review'
    Expect (Sql "SELECT MIN(SourceKind) FROM dbo.QuestionOutcomes WHERE SourceId='$($ah.body.data.id)';") 'review' 'review outcomes kind'
    Expect (Card '1' 'c.InNotebook,c.CorrectStreak,c.Reps') '1|1|2' 'n1 streak 1 after review'
    # Đúng lần nữa cùng ngày không tính; giả lập lần đúng trước cách 2 ngày và thẻ đã đến hạn
    Sql "UPDATE c SET LastCorrectAtUtc=DATEADD(day,-2,SYSUTCDATETIME()), LastReviewAtUtc=DATEADD(day,-2,SYSUTCDATETIME()), DueAtUtc=DATEADD(hour,-1,SYSUTCDATETIME())
      FROM dbo.ReviewCards c JOIN dbo.Questions q ON q.Id=c.SourceQuestionId WHERE c.UserId='$student' AND q.Content=N'T23 $tag n1';" | Out-Null
    $o2 = (Call 'GET' "$review/overview" $token).body.data.subjects | Where-Object { $_.id -eq $subject }
    Expect "$($o2.dueCount)|$($o2.dueNotebookCount)" '1|1' 'n1 due'
    $due = Call 'POST' "$practice/review" $token @{ subjectId = $subject; cbm = $true }
    Expect "$($due.status)|$(@($due.body.data.questions).Count)|$($due.body.data.criteria.cbm)" '201|1|True' 'due review with CBM'
    $dq = @($due.body.data.questions)[0]
    $dc = Call 'POST' "$practice/$($due.body.data.id)/questions/$($dq.id)/check" $token @{ revision = 0; selectedAnswerIds = @((Opt $dq 'OK')); confidence = 3 }
    Expect "$($dc.status)|$($dc.body.data.result.isCorrect)" '200|True' 'check due review'
    $df = Call 'POST' "$practice/$($due.body.data.id)/finish" $token @{ revision = $dc.body.data.revision }
    Expect "$($df.status)|$($df.body.data.cbmScore)" '200|3' 'finish due review (+3)'
    Expect (Card '1' 'c.InNotebook,c.CorrectStreak,CASE WHEN c.ResolvedAtUtc IS NULL THEN 0 ELSE 1 END,CASE WHEN c.DueAtUtc > DATEADD(day,1,SYSUTCDATETIME()) THEN 1 ELSE 0 END') '0|2|1|1' 'n1 resolved, scheduled later'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject" $token).body.data.totalCount 1 'notebook down to 1'
    $mine = @((Call 'GET' "$practice/mine?page=1&pageSize=10" $token).body.data.items)
    Expect @($mine | Where-Object { $_.kind -eq 'review' }).Count 2 'history lists review sessions'
    Pass 'chưa đến hạn 409, ôn trước tạo phiên review, đúng 2 ngày khác nhau rời sổ, CBM ở phiên ôn'

    Write-Output '== Bài thi: chỉ vào sổ sau khi được xem lại'
    $start = Call 'POST' "/web/exam-schedules/$schedule/attempts" $token
    Expect $start.status 200 'start exam'
    $attempt = $start.body.data.attemptId; $eq = @($start.body.data.questions)
    $eAnswers = @($eq | ForEach-Object { @{ questionId = $_.id; selectedAnswerIds = @((Opt $_ $(if ((N $_) -eq '2') { 'NO' } else { 'OK' }))); confidence = 3 } })
    $es = Call 'PUT' "/web/attempts/$attempt/answers" $token @{ revision = $start.body.data.revision; answers = $eAnswers }
    Expect $es.status 200 'save exam'
    if ($es.raw -match '"confidence"') { throw 'Bài thi giữ confidence.' }
    Expect (Call 'POST' "/web/attempts/$attempt/submit" $token @{ revision = $es.body.data.revision }).status 200 'submit exam'
    Expect (Sql "SELECT COUNT(*) FROM dbo.QuestionOutcomes WHERE SourceId='$attempt' AND Confidence IS NOT NULL;") '0' 'exam outcomes no confidence'
    $q3Guid = @($eq | Where-Object { (N $_) -eq '3' })[0].id
    $early = Call 'POST' "$review/notebook" $token @{ sourceKind = 'exam'; sourceId = $attempt; questionId = $q3Guid }
    Expect "$($early.status)|$($early.body.message)" '404|NOTEBOOK_SOURCE_NOT_FOUND' 'add from exam before release'
    Call 'GET' "$review/overview" $token | Out-Null
    Expect (Sql "SELECT COUNT(*) FROM dbo.ReviewCards c JOIN dbo.Questions q ON q.Id=c.SourceQuestionId WHERE c.UserId='$student' AND q.Content=N'T23 $tag n2';") '0' 'open schedule not applied'
    # Review T23: thẻ n2 đã được ôn SAU lúc thi (kết quả thi đến muộn) → FSRS giữ nguyên nhưng câu sai vẫn phải vào sổ
    Sql "INSERT dbo.ReviewCards(UserId,SourceQuestionId,SubjectId,Stability,Difficulty,DueAtUtc,LastReviewAtUtc,Reps,Lapses,InNotebook,Origin,ReasonCode,Note,
      CorrectStreak,LastCorrectAtUtc,WrongCount,LastWrongAtUtc,LastWrongSourceKind,ResolvedAtUtc,CreatedAtUtc,UpdatedAtUtc)
      SELECT '$student',Id,$subject,3.5,5.0,DATEADD(day,3,SYSUTCDATETIME()),DATEADD(minute,1,SYSUTCDATETIME()),7,0,0,N'wrong',NULL,NULL,1,SYSUTCDATETIME(),0,NULL,NULL,NULL,SYSUTCDATETIME(),SYSUTCDATETIME()
      FROM dbo.Questions WHERE Content=N'T23 $tag n2';" | Out-Null
    Sql "UPDATE dbo.ExamSchedules SET StartTime=DATEADD(hour,-2,SYSUTCDATETIME()), EndTime=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id=$schedule;" | Out-Null
    $nbExam = Call 'GET' "$review/notebook?subjectId=$subject&source=exam" $token
    Expect $nbExam.body.data.totalCount 1 'exam wrong answer in notebook after release'
    Expect "$($nbExam.body.data.items[0].lastWrongSourceKind)|$($nbExam.body.data.items[0].content)" "exam|T23 $tag n2" 'exam card is n2'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ReviewCardSources WHERE UserId='$student' AND SourceId='$attempt' AND SourceKind='exam';") '1' 'exam source recorded'
    Call 'GET' "$review/overview" $token | Out-Null
    Expect (Card '2' 'c.WrongCount,c.Reps,c.CorrectStreak,c.InNotebook') '1|7|0|1' 'exam applied once; late outcome: notebook yes, FSRS untouched'
    $rq = Call 'GET' "/web/attempts/$attempt/review" $token
    $q3Review = @($rq.body.data.questions | Where-Object { (N $_) -eq '3' })[0].id
    Expect (Call 'POST' "$review/notebook" $otherToken @{ sourceKind = 'exam'; sourceId = $attempt; questionId = $q3Review }).status 404 'other student cannot add'
    $bad = Call 'POST' "$review/notebook" $token @{ sourceKind = 'exam'; sourceId = $attempt; questionId = [Guid]::NewGuid() }
    Expect "$($bad.status)|$($bad.body.message)" '400|NOTEBOOK_QUESTION_INVALID' 'unknown question'
    Expect (Call 'POST' "$review/notebook" $token @{ sourceKind = 'mock'; sourceId = $attempt; questionId = $q3Review }).status 400 'invalid source kind'
    $add = Call 'POST' "$review/notebook" $token @{ sourceKind = 'exam'; sourceId = $attempt; questionId = $q3Review }
    Expect "$($add.status)|$($add.body.data.origin)" '200|manual' 'manual add from exam'
    $addPr = Call 'POST' "$review/notebook" $token @{ sourceKind = 'practice'; sourceId = $prId; questionId = $q1.id }
    Expect "$($addPr.status)|$($addPr.body.data.origin)" '200|manual' 'resolved card re-added by hand → manual'
    Expect (Call 'GET' "$review/notebook?subjectId=$subject" $token).body.data.totalCount 4 'notebook 4 (n1 n2 n3 n4)'
    # Review T23: lọc nguồn "practice" không lẫn câu tự thêm chưa sai lại (n3: LastWrongSourceKind NULL)
    Expect (Call 'GET' "$review/notebook?subjectId=$subject&source=practice" $token).body.data.totalCount 2 'filter practice excludes manual never-wrong'
    Pass 'lịch chưa kết thúc → không áp dụng/không thêm tay; sau khi kết thúc → n2 vào sổ một lần; thêm tay n3, thêm lại n1 (manual)'

    Write-Output '== Bỏ khỏi sổ, câu bị ẩn'
    Expect (Call 'DELETE' "$review/notebook/$n4Id" $otherToken).status 404 'other student remove'
    Expect (Call 'DELETE' "$review/notebook/$n4Id" $token).status 200 'remove n4'
    Expect (Card '4' 'c.InNotebook') '0' 'n4 out of notebook, card kept'
    Expect (Call 'PUT' "$review/notebook/$n4Id" $token @{ reasonCode = 'guess' }).status 404 'update removed item'
    Sql "UPDATE dbo.Questions SET Status=0 WHERE Content=N'T23 $tag n3';" | Out-Null
    $n3Id = [int](Sql "SELECT Id FROM dbo.Questions WHERE Content=N'T23 $tag n3';")
    Expect (Call 'GET' "$review/notebook?subjectId=$subject" $token).body.data.totalCount 2 'hidden question excluded'
    Expect (Call 'GET' "$review/notebook/$n3Id" $token).status 404 'hidden question detail'
    Pass 'bỏ khỏi sổ giữ thẻ, chỉ chủ thẻ; câu bị ẩn không hiện'
    Write-Output "TOBE_T23_REVIEW_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = "'$student','$other'"
    Clean "DELETE dbo.ReviewCardSources WHERE UserId IN ($users); DELETE dbo.ReviewCards WHERE UserId IN ($users);"
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users);"
    Clean "DELETE dbo.ReviewFlags WHERE UserId IN ($users); DELETE dbo.PracticeSessions WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam);
      DELETE dbo.ExamSchedules WHERE ExamId=$exam; DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam);
      DELETE dbo.ExamDetails WHERE ExamId=$exam; DELETE dbo.Exams WHERE Id=$exam;" }
    if ($subject -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId IN (SELECT Id FROM dbo.Classes WHERE ClassCode=N'T23-$tag'); DELETE dbo.Classes WHERE ClassCode=N'T23-$tag';
      DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject; DELETE dbo.Questions WHERE SubjectId=$subject;
      DELETE dbo.Chapters WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.RefreshTokens WHERE UserId IN ($users); DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N'$email';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
