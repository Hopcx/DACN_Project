# To-be T29 - Copilot soan de theo ma tran (cong AI gia): ma tran chuong x muc do, luoi kha dung (p thuc nghiem, cau da lo),
#   xem truoc (tai lap theo seed, doan nguyen khoi, thieu cau), tao nhieu ma de trong mot transaction, khoa khi bai thi cong khai;
#   AI soan nhap cau (Status 0, loc trung, cache am, chi phi), duyet (gan hieu sai goi y) / bo, hau kiem, han muc ngay chung.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development, Ai__Enabled=true, Ai__Provider=fake) trỏ vào DB bản sao đã áp migration T29.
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
function ErrCode($r) { return "$($r.status)|$(([string]$r.body.message).Split(':')[0])" }
function Code($r) { return "$($r.status)|$(([string]$r.body.message).Split(':')[0])" }
function CloneUser([Guid]$id, [string]$name, [Guid]$seed, [string]$level = '') {
    $levelSql = if ($level) { $level } else { 'LevelId' }
    Sql "INSERT dbo.Users(Id,FullName,UserName,Email,PasswordHash,LevelId,Status,EmailVerifiedAt,DateOfBirth,Address,Sex)
      SELECT '$id',N'T29 $name',N't29$name$tag',N't29$name$tag@example.invalid',PasswordHash,$levelSql,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t29$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }

$seed = [Guid]::Empty; $editor = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $mail = $null
$takers = 1..10 | ForEach-Object { [Guid]::NewGuid() }
$subject = 0; $subject2 = 0; $exam = 0; $examPub = 0; $examOld = 0
try {
    if ([int](Sql "SELECT COUNT(*) FROM dbo.AiArtifacts WHERE CreatedAtUtc >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()),MONTH(SYSUTCDATETIME()),1);") -ne 0) {
        throw 'AiArtifacts của tháng này trong DB bản sao không rỗng (lần chạy trước chưa dọn?) — ngân sách sẽ lệch.' }
    $email = "t29seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T29 s0'; userName = "t29seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS = [string]$login.body.data.accessToken
    $editorEmail = CloneUser $editor 'editor' $seed '2'
    Sql "INSERT dbo.UserPermissions(UserId,PermissionId) VALUES ('$editor',1),('$editor',2);" | Out-Null
    $tokenE = LoginToken $editorEmail
    $tokenA = LoginToken (CloneUser $admin 'admin' $seed '1')
    $i = 0; foreach ($t in $takers) { $i++; CloneUser $t "taker$i" $seed | Out-Null }
    $takerValues = ($takers | ForEach-Object { "('$_')" }) -join ','

    # Môn S: C1/L1 6 câu lẻ (k1..k6; k1, k2 có 10 lượt thi → có dữ liệu + đã lộ) + 1 câu ngừng; C1/L2 3 câu; C2/L1 4 câu;
    # C2/L2 đoạn 2 câu con + 2 câu lẻ; 1 câu không mức độ. Bài thi E (nháp, 6 câu), Epub (công khai), Eold (đã thi, nguồn dữ liệu).
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$editor';
INSERT dbo.Subjects(Name,Status) VALUES (N'T29 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Subjects(Name,Status) VALUES (N'T29 mon khac $tag',1); DECLARE @s2 int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T29 C1 $tag',1,1,SYSUTCDATETIME()); DECLARE @c1 int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s,N'T29 C2 $tag',2,1,SYSUTCDATETIME()); DECLARE @c2 int=SCOPE_IDENTITY();
INSERT dbo.Chapters(SubjectId,Name,SortOrder,Status,CreatedAt) VALUES (@s2,N'T29 X $tag',1,1,SYSUTCDATETIME()); DECLARE @cx int=SCOPE_IDENTITY();
DECLARE @Q TABLE(K nvarchar(10), Id int, OkId int, BadId int);
DECLARE @n int=1, @qid int;
WHILE @n <= 18 BEGIN
  DECLARE @k nvarchar(10) = CASE WHEN @n<=6 THEN CONCAT(N'k',@n) WHEN @n<=9 THEN CONCAT(N'm',@n-6) WHEN @n<=13 THEN CONCAT(N'r',@n-9) WHEN @n<=15 THEN CONCAT(N'g',@n-13) WHEN @n<=17 THEN CONCAT(N't',@n-15) ELSE N'off' END;
  INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId,GroupId,GroupOrder)
  VALUES (CONCAT(N'T29 $tag cau ',@k),SYSUTCDATETIME(),CASE WHEN @k=N'off' THEN 0 ELSE 1 END,@s,2,
    CASE WHEN @n<=9 OR @k=N'off' THEN @c1 ELSE @c2 END, CASE WHEN @n<=6 OR @k=N'off' OR (@n BETWEEN 10 AND 13) THEN 1 ELSE 2 END,NULL,NULL);
  SET @qid=SCOPE_IDENTITY();
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@qid,CONCAT(N'OK-',@k),1,1); INSERT @Q(K,Id,OkId) VALUES (@k,@qid,SCOPE_IDENTITY());
  INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@qid,CONCAT(N'SAI-',@k),0,1); UPDATE @Q SET BadId=SCOPE_IDENTITY() WHERE K=@k;
  SET @n+=1;
END
INSERT dbo.QuestionGroups(SubjectId,Title,Content,Status,CreatedAt) VALUES (@s,N'T29 doan $tag',N'Doan doc $tag',1,SYSUTCDATETIME()); DECLARE @g int=SCOPE_IDENTITY();
UPDATE dbo.Questions SET GroupId=@g, GroupOrder=CASE WHEN Id=(SELECT Id FROM @Q WHERE K=N'g1') THEN 1 ELSE 2 END WHERE Id IN (SELECT Id FROM @Q WHERE K IN (N'g1',N'g2'));
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,ChapterId,QuestionLevelId) VALUES (N'T29 $tag cau nolevel',SYSUTCDATETIME(),1,@s,2,@c1,NULL);
INSERT dbo.Misconceptions(SubjectId,ChapterId,Name,NormalizedName,Description,Status,CreatedAt) VALUES (@s,@c1,N'HS $tag',N'hs $tag',N'Nham $tag',1,SYSUTCDATETIME());
DECLARE @m int=SCOPE_IDENTITY();
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult) VALUES(N'T29 de $tag',@s,6,1,2,6,3,30,1);
DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult) VALUES(N'T29 de pub $tag',@s,6,1,1,6,3,30,1);
DECLARE @ep int=SCOPE_IDENTITY();
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult) VALUES(N'T29 de cu $tag',@s,2,1,1,2,1,30,1);
DECLARE @eo int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@eo,N'OLD',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
DECLARE @vo int=SCOPE_IDENTITY();
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) SELECT @vo,Id,1 FROM @Q WHERE K IN (N'k1',N'k2');
DECLARE @past datetime2=DATEADD(day,-3,SYSUTCDATETIME());
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc) VALUES (@eo,N'T29 cu',@past,DATEADD(hour,1,@past),1,1);
DECLARE @so int=SCOPE_IDENTITY();
DECLARE @snap nvarchar(max)=(SELECT 8 AS version, (SELECT 1 AS point, q.Id AS sourceQuestionId, 2 AS questionTypeId,
  (SELECT x.Id AS sourceAnswerId, CAST(x.Ok AS bit) AS isCorrect FROM (VALUES (q.OkId,1),(q.BadId,0)) x(Id,Ok) FOR JSON PATH) AS options
  FROM @Q q WHERE q.K IN (N'k1',N'k2') ORDER BY q.K FOR JSON PATH) AS questions FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @A TABLE(U uniqueidentifier, Id uniqueidentifier DEFAULT NEWID());
INSERT @A(U) VALUES $takerValues;
INSERT dbo.ExamAttempts(Id,UserId,ExamScheduleId,ExamId,ExamDetailId,StartedAtUtc,DeadlineUtc,FinishedAtUtc,State,Revision,SnapshotJson,DraftJson,PassMark,AllowViewResult)
SELECT Id,U,@so,@eo,@vo,@past,DATEADD(minute,30,@past),DATEADD(minute,20,@past),N'submitted',0,@snap,N'[]',1,1 FROM @A;
INSERT dbo.ExamAttemptSubmissions(ExamAttemptId,SubmittedAtUtc,TimeTakenSeconds,TotalMark,IsPassed,AnswersJson) SELECT Id,DATEADD(minute,20,@past),60,1,1,N'[]' FROM @A;
INSERT dbo.QuestionOutcomes(SourceKind,SourceId,SnapshotQuestionId,UserId,SubjectId,ExamScheduleId,SourceQuestionId,ChapterId,TagIdsJson,IsCorrect,ScoreFraction,IsAnswered,SelectedAnswerIdsJson,FinishedAtUtc,ClassificationSource)
SELECT N'exam',a.Id,NEWID(),a.U,@s,@so,q.Id,@c1,N'[]',CASE WHEN q.K=N'k1' THEN 1 ELSE 0 END,CASE WHEN q.K=N'k1' THEN 1 ELSE 0 END,1,
  CONCAT('[',CASE WHEN q.K=N'k1' THEN q.OkId ELSE q.BadId END,']'),DATEADD(minute,20,@past),N'snapshot'
FROM @A a CROSS JOIN @Q q WHERE q.K IN (N'k1',N'k2');
COMMIT;
SELECT CONCAT(@s,'|',@s2,'|',@c1,'|',@c2,'|',@cx,'|',@e,'|',@ep,'|',@eo,'|',@m,'|',(SELECT Id FROM @Q WHERE K=N'k1'),'|',(SELECT Id FROM @Q WHERE K=N'k2'),'|',
  (SELECT Id FROM @Q WHERE K=N'm1'),'|',(SELECT Id FROM @Q WHERE K=N'g1'),'|',(SELECT Id FROM @Q WHERE K=N'g2'),'|',(SELECT Id FROM @Q WHERE K=N'off'));
"@
    $p = $ids.Split('|') | ForEach-Object { [int]$_ }
    $subject, $subject2, $c1, $c2, $cx, $exam, $examPub, $examOld, $mis, $k1, $k2, $m1, $g1, $g2, $off = $p
    $base = "/web/exams/$exam/blueprint"

    Write-Output '== Quyền'
    Expect (Call 'GET' $base).status 401 'anonymous'
    Expect (Call 'GET' $base $tokenS).status 403 'student'
    Expect (Call 'POST' "/web/subjects/$subject/ai/question-drafts" $tokenS @{ questionLevelId = 1; questionTypeId = 2; count = 1 }).status 403 'student drafts'
    Pass 'chưa đăng nhập 401; học viên 403'

    Write-Output '== Ma trận: mặc định, lưới khả dụng'
    $g = Call 'GET' $base $tokenE
    Expect "$($g.status)|$($g.body.data.exists)|$($g.body.data.numberOfQuestions)|$($g.body.data.variantCount)|$($g.body.data.exposureDays)" '200|False|6|1|365' 'default view'
    Expect (Code (Call 'GET' '/web/exams/2147480000/blueprint' $tokenE)) '404|EXAM_NOT_FOUND' 'unknown exam'
    $cells = (Call 'GET' "$base/cells" $tokenE).body.data
    function Cell($chapter, $level) { return @($cells.cells | Where-Object { "$($_.chapterId)" -eq "$chapter" -and $_.questionLevelId -eq $level })[0] }
    $x = Cell $c1 1; Expect "$($x.available)|$($x.exposed)|$($x.withData)" '6|2|2' 'C1/L1: 6 active (off excluded), k1 k2 exposed + data'
    $x = Cell $c2 2; Expect "$($x.available)" '4' 'C2/L2: group (2) + 2 singles'
    $x = Cell '' 1; Expect "$($x.available)|$($x.exposed)" '10|2' 'any chapter / L1'
    Expect "$(@($cells.chapters).Count)|$($cells.minAnswers)" '2|10' 'chapters of subject only'
    Expect "$((Call 'GET' "$base/cells?exposureDays=1" $tokenE).body.data.cells | Where-Object { "$($_.chapterId)" -eq "$c1" -and $_.questionLevelId -eq 1 } | ForEach-Object exposed)" '0' 'exposure window 1 day'
    Pass 'lưới: câu ngừng/không mức độ bị loại, đoạn đếm đủ, lộ đề theo cửa sổ'

    Write-Output '== Lưu ma trận: kiểm lỗi'
    Expect (Code (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 1; count = 2 }) })) '400|BLUEPRINT_TOTAL' 'total'
    Expect (Code (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $cx; questionLevelId = 1; count = 6 }) })) '400|BLUEPRINT_INVALID' 'other subject chapter'
    Expect (Code (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 1; count = 3 }, @{ chapterId = $c1; questionLevelId = 1; count = 3 }) })) '400|BLUEPRINT_INVALID' 'duplicate cell'
    Expect (Code (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 1; count = 6 }); variantCount = 11 })) '400|BLUEPRINT_INVALID' 'variant count'
    Expect (Code (Call 'PUT' "/web/exams/$examPub/blueprint" $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 1; count = 6 }) })) '409|BLUEPRINT_LOCKED' 'public exam locked'
    Expect (Code (Call 'POST' "$base/preview" $tokenE @{})) '404|BLUEPRINT_NOT_FOUND' 'preview before save'
    Pass 'tổng số câu, chương khác môn, ô trùng, số mã đề, bài công khai, chưa có ma trận'

    Write-Output '== Ô thiếu câu'
    Expect (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 2; count = 5 }, @{ questionLevelId = 1; count = 1 }) }).status 200 'save short matrix'
    $pv = (Call 'POST' "$base/preview" $tokenE @{ seed = 5 }).body.data
    $sh = @($pv.shortages)[0]
    Expect "$(@($pv.variants).Count)|$(@($pv.shortages).Count)|$($sh.available)|$($sh.needed)|$($sh.chapterName)" "0|1|3|5|T29 C1 $tag" 'shortage C1/L2 3/5'
    Pass 'thiếu câu → không sinh mã đề, báo ô và tên chương'

    Write-Output '== Xem trước: 3 mã đề, tái lập theo seed, tránh câu lộ, đoạn nguyên khối'
    $matrix = @(@{ chapterId = $c1; questionLevelId = 1; count = 2 }, @{ chapterId = $c2; questionLevelId = 2; count = 2 }, @{ questionLevelId = 1; count = 2 })
    $sv = Call 'PUT' $base $tokenE @{ cells = $matrix; variantCount = 3; exposureDays = 365 }
    Expect "$($sv.status)|$($sv.body.data.exists)|$(@($sv.body.data.cells).Count)|$($sv.body.data.variantCount)" '200|True|3|3' 'save matrix'
    $pv = (Call 'POST' "$base/preview" $tokenE @{ seed = 77 }).body.data
    Expect "$(@($pv.variants).Count)|$(@($pv.shortages).Count)|$($pv.seed)" '3|0|77' 'three variants'
    foreach ($v in $pv.variants) {
        Expect "$(@($v.questionIds).Count)|$(@($v.questionIds | Select-Object -Unique).Count)|$(@($v.exposedIds).Count)" '6|6|0' "variant $($v.index) size, no exposed"
        [int[]]$qs = @($v.questionIds | ForEach-Object { [int]$_ })
        if ($qs -contains $g1 -or $qs -contains $g2) {
            Expect "$($qs -contains $g1)|$($qs -contains $g2)|$([Math]::Abs([array]::IndexOf($qs, $g2) - [array]::IndexOf($qs, $g1)))" 'True|True|1' "variant $($v.index) group whole"
        }
    }
    Expect "$(@($pv.variants.suggestedCode) -join ',')" 'MD01,MD02,MD03' 'suggested codes'
    $again = (Call 'POST' "$base/preview" $tokenE @{ seed = 77 }).body.data
    Expect "$(($again.variants | ForEach-Object { $_.questionIds -join ',' }) -join ';')" "$(($pv.variants | ForEach-Object { $_.questionIds -join ',' }) -join ';')" 'same seed same plan'
    $ck1 = @($pv.candidates | Where-Object id -eq $k1)[0]
    Expect "$($ck1.hasData)|$($ck1.p)|$($ck1.exposed)|$($ck1.aiOrigin)" 'True|1|True|False' 'candidate k1: empirical p, exposed'
    $ck2 = @($pv.candidates | Where-Object id -eq $k2)[0]
    Expect "$($ck2.p)" '0' 'candidate k2 p 0'
    $cm = @($pv.candidates | Where-Object id -eq $m1)
    Expect $cm.Count 0 'C1/L2 not a candidate of this matrix'
    Pass 'đúng số câu, không trùng, đoạn liền nhau, không lấy câu đã lộ khi còn câu mới, seed tái lập'

    Write-Output '== Tạo mã đề'
    $bad = @($pv.variants[0].questionIds); $bad[0] = $m1
    Expect (Code (Call 'POST' "$base/variants" $tokenE @{ variants = @(@{ code = 'X1'; questionIds = $bad }) })) '400|BLUEPRINT_MISMATCH' 'mismatch'
    Expect (Code (Call 'POST' "$base/variants" $tokenE @{ variants = @(@{ code = 'X1'; questionIds = $pv.variants[0].questionIds }, @{ code = 'x1'; questionIds = $pv.variants[1].questionIds }) })) '400|BLUEPRINT_INVALID' 'duplicate codes'
    $body = @{ variants = @($pv.variants | ForEach-Object { @{ code = $_.suggestedCode; questionIds = $_.questionIds } }) }
    $cr = Call 'POST' "$base/variants" $tokenE $body
    Expect "$($cr.status)|$(@($cr.body.data).Count)|$(@($cr.body.data | Where-Object status -eq 2).Count)" '200|3|3' 'created 3 draft variants'
    Expect (Sql "SELECT CONCAT(COUNT(DISTINCT d.Id),'|',COUNT(*),'|',MIN(q.Point),'|',MAX(q.Point)) FROM dbo.ExamDetails d JOIN dbo.ExamDetailQuestions q ON q.ExamDetailId=d.Id WHERE d.ExamId=$exam;") '3|18|1|1' 'DB variants'
    $atomic = Call 'POST' "$base/variants" $tokenE @{ variants = @(@{ code = 'MD09'; questionIds = $pv.variants[0].questionIds }, @{ code = 'MD01'; questionIds = $pv.variants[1].questionIds }) }
    Expect "$($atomic.status)" '409' 'existing code → 409'
    Expect (Sql "SELECT COUNT(*) FROM dbo.ExamDetails WHERE ExamId=$exam AND Code=N'MD09';") '0' 'atomic: MD09 rolled back'
    Expect "$(@((Call 'POST' "$base/preview" $tokenE @{ seed = 1 }).body.data.variants.suggestedCode) -join ',')" 'MD04,MD05,MD06' 'next free codes'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action IN (N'exam.blueprint',N'exam.blueprint.variants');") '3' 'audit (2 saves + create)'
    Pass 'khớp ma trận, mã trùng, tạo trong một transaction, trạng thái nháp, audit'

    Write-Output '== AI soạn nháp câu'
    $draftUrl = "/web/subjects/$subject/ai/question-drafts"
    Expect (Err (Call 'POST' $draftUrl $tokenE @{ questionLevelId = 2; questionTypeId = 4; count = 1 })) '400|AI_UNSUPPORTED_TYPE' 'type 4'
    Expect (Err (Call 'POST' $draftUrl $tokenE @{ questionLevelId = 2; questionTypeId = 2; count = 6 })) '400|AI_DRAFT_INVALID' 'count 6'
    Expect (Err (Call 'POST' $draftUrl $tokenE @{ chapterId = $cx; questionLevelId = 2; questionTypeId = 2; count = 1 })) '400|CHAPTER_INVALID' 'chapter of other subject'
    Expect (Err (Call 'POST' "/web/subjects/2147480000/ai/question-drafts" $tokenE @{ questionLevelId = 2; questionTypeId = 2; count = 1 })) '404|SUBJECT_NOT_FOUND' 'unknown subject'
    $req = @{ chapterId = $c1; questionLevelId = 2; questionTypeId = 2; count = 2; note = "dao ham $tag" }
    $gen = Call 'POST' $draftUrl $tokenE $req
    Expect "$($gen.status)|$(@($gen.body.data.created).Count)|$($gen.body.data.droppedDuplicates)|$($gen.body.data.costUsd)|$($gen.body.data.model)" '200|2|0||fake-model' 'generated 2 (no cost for teacher)'
    $d1 = [int]$gen.body.data.created[0].questionId; $d2 = [int]$gen.body.data.created[1].questionId
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MIN(q.Status),'|',MAX(q.Status),'|',COUNT(DISTINCT a.BatchId),'|',SUM(a.CostMicroUsd),'|',MAX(a.CostMicroUsd),'|',MIN(a.Status),'|',MIN(a.PromptVersion)) FROM dbo.AiArtifacts a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE a.Kind=N'questionDraft' AND a.SubjectId=$subject;") '2|0|0|1|46000|46000|draft|question-draft/v1' 'drafts Status 0, one batch, cost on first row'
    Expect (Sql "SELECT CONCAT(QuestionLevelId,'|',ChapterId,'|',QuestionTypeId,'|',(SELECT COUNT(*) FROM dbo.Answers WHERE QuestionId=$d1),'|',CASE WHEN Explanation IS NULL THEN 0 ELSE 1 END) FROM dbo.Questions WHERE Id=$d1;") "2|$c1|2|4|1" 'question saved in cell'
    $qd = (Call 'GET' "/web/questions/$d1" $tokenE).body.data
    Expect "$($qd.aiOrigin)|$($qd.status)" 'aiDraft|0' 'aiOrigin aiDraft'
    $pend = (Call 'GET' $draftUrl $tokenE).body.data
    Expect "$(@($pend).Count)|$(@($pend | Where-Object questionId -eq $d1)[0].suggestedMisconceptions)|$(@($pend)[0].note)" "2|1|dao ham $tag" 'pending list'
    Expect "$((Call 'GET' "$base/cells" $tokenE).body.data.cells | Where-Object { "$($_.chapterId)" -eq "$c1" -and $_.questionLevelId -eq 2 } | ForEach-Object available)" '3' 'drafts not candidates'
    Pass 'kiểm đầu vào; tạo 2 câu Status 0 + nguồn gốc; chi phí ẩn với giảng viên; chưa vào bộ chọn'

    Write-Output '== Lọc trùng (Admin thấy chi phí), từ chối + cache âm, hạn mức ngày chung'
    $dup = Call 'POST' $draftUrl $tokenA $req
    Expect "$($dup.status)|$(@($dup.body.data.created).Count)|$($dup.body.data.droppedDuplicates)|$($dup.body.data.costUsd)" '200|0|2|0.046' 'all duplicates, admin sees cost'
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MAX(ContentJson),'|',MAX(CostMicroUsd)) FROM dbo.AiArtifacts WHERE Kind=N'questionDraft' AND SubjectId=$subject AND QuestionId IS NULL AND CreatedBy='$admin';") '1|{"error":"AI_ALL_DUPLICATES"}|46000' 'cost row without question'
    $ref = @{ chapterId = $c1; questionLevelId = 2; questionTypeId = 2; count = 1; note = "[ai-refuse] $tag" }
    Expect (Err (Call 'POST' $draftUrl $tokenE $ref)) '422|AI_REFUSED' 'refused'
    Expect (Err (Call 'POST' $draftUrl $tokenE $ref)) '422|AI_REFUSED' 'refused again (negative cache)'
    Expect (Sql "SELECT CONCAT(COUNT(*),'|',MAX(CostMicroUsd)) FROM dbo.AiArtifacts WHERE Kind=N'questionDraft' AND SubjectId=$subject AND ContentJson LIKE N'%AI[_]REFUSED%';") '1|6400' 'refusal billed once'
    Expect "$((Call 'GET' '/web/ai/status' $tokenE).body.data.todayUsed)" '2' 'daily usage counts calls (batches), not rows'
    Pass 'trùng ngân hàng → không tạo câu, vẫn ghi chi phí; từ chối tính tiền một lần'

    Write-Output '== Không kích hoạt qua form; sửa rồi duyệt; bỏ'
    $full = (Call 'GET' "/web/questions/$d1" $tokenE).body.data
    function QBody($q, [int]$status) {
        return @{ content = "$($q.content) (GV sua)"; status = $status; subjectId = $q.subjectId; questionTypeId = $q.questionTypeId; questionLevelId = $q.questionLevelId;
            chapterId = $q.chapterId; explanation = $q.explanation; tagIds = @(); answers = @($q.answers | ForEach-Object { @{ content = $_.content; isCorrect = $_.isCorrect; explanation = $_.explanation } }) }
    }
    $act = Call 'PUT' "/web/questions/$d1" $tokenE (QBody $full 1)
    Expect "$($act.status)|$(([string]$act.body.message).Split(':')[0])" '400|AI_DRAFT_NOT_APPROVED' 'activate via form blocked'
    # Review N4: câu chờ duyệt không đổi môn
    $moved = QBody $full 0; $moved.subjectId = $subject2; $moved.chapterId = $null
    Expect (ErrCode (Call 'PUT' "/web/questions/$d1" $tokenE $moved)) '400|AI_DRAFT_SUBJECT_LOCKED' 'pending draft cannot change subject'
    Expect (Call 'PUT' "/web/questions/$d1" $tokenE (QBody $full 0)).status 200 'edit draft (Status 0)'
    $ap = Call 'POST' "/web/questions/$d1/ai-draft/approve" $tokenE
    Expect "$($ap.status)|$($ap.body.data.linkedMisconceptions)" '200|1' 'approved, misconception linked after edit'
    Expect (Sql "SELECT CONCAT(q.Status,'|',a.Status,'|',CASE WHEN a.ReviewedBy='$editor' THEN 1 ELSE 0 END,'|',(SELECT COUNT(*) FROM dbo.AnswerMisconceptions am JOIN dbo.Answers x ON x.Id=am.AnswerId WHERE x.QuestionId=q.Id AND am.MisconceptionId=$mis AND x.IsCorrect=0)) FROM dbo.Questions q JOIN dbo.AiArtifacts a ON a.QuestionId=q.Id WHERE q.Id=$d1;") '1|approved|1|1' 'DB after approve'
    Expect "$((Call 'GET' "/web/questions/$d1" $tokenE).body.data.aiOrigin)" 'ai' 'aiOrigin ai'
    Expect (Err (Call 'POST' "/web/questions/$d1/ai-draft/approve" $tokenE)) '404|AI_DRAFT_NOT_FOUND' 'approve twice'
    Expect (Call 'POST' "/web/questions/$d2/ai-draft/discard" $tokenE).status 200 'discard'
    Expect (Sql "SELECT CONCAT(q.Status,'|',a.Status) FROM dbo.Questions q JOIN dbo.AiArtifacts a ON a.QuestionId=q.Id WHERE q.Id=$d2;") '255|rejected' 'DB after discard'
    # Review R1: nút "Hiện" (PUT Status 1) không đưa câu AI đã bỏ vào dùng
    $gone = (Call 'GET' "/web/questions/$d2" $tokenE).body.data
    Expect (ErrCode (Call 'PUT' "/web/questions/$d2" $tokenE (QBody $gone 1))) '400|AI_DRAFT_DISCARDED' 'discarded AI draft cannot be restored'
    Expect (Sql "SELECT Status FROM dbo.Questions WHERE Id=$d2;") '255' 'discarded draft stays hidden'
    # Câu AI đã duyệt vẫn ẩn/hiện bình thường
    $approved = (Call 'GET' "/web/questions/$d1" $tokenE).body.data
    Expect (Call 'PUT' "/web/questions/$d1" $tokenE (QBody $approved 0)).status 200 'approved AI question can be turned off'
    Expect (Call 'PUT' "/web/questions/$d1" $tokenE (QBody $approved 1)).status 200 'approved AI question can be turned on again'
    Expect (Err (Call 'POST' "/web/questions/$off/ai-draft/approve" $tokenE)) '404|AI_DRAFT_NOT_FOUND' 'human question not a draft'
    Expect "$(@((Call 'GET' $draftUrl $tokenE).body.data).Count)" '0' 'pending empty'
    Expect (Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$editor' AND Action IN (N'ai.question-draft',N'ai.question-draft.approve',N'ai.question-draft.discard');") '3' 'audit drafts'
    Pass 'chặn kích hoạt qua form; duyệt gắn hiểu sai theo nội dung; bỏ = xóa mềm'

    Write-Output '== Câu AI đã duyệt vào bộ chọn; hậu kiểm; chi phí'
    Expect "$((Call 'GET' "$base/cells" $tokenE).body.data.cells | Where-Object { "$($_.chapterId)" -eq "$c1" -and $_.questionLevelId -eq 2 } | ForEach-Object available)" '4' 'approved AI question is a candidate'
    Expect (Call 'PUT' $base $tokenE @{ cells = @(@{ chapterId = $c1; questionLevelId = 2; count = 4 }, @{ questionLevelId = 1; count = 2 }) }).status 200 'matrix with C1/L2 = 4'
    $pv2 = (Call 'POST' "$base/preview" $tokenE @{ seed = 3 }).body.data
    Expect "$(@($pv2.candidates | Where-Object { $_.id -eq $d1 -and $_.aiOrigin })[0].id)|$(@($pv2.variants[0].questionIds) -contains $d1)" "$d1|True" 'AI candidate flagged and picked'
    $au = Call 'GET' "/web/subjects/$subject/ai/question-audit" $tokenE
    Expect "$($au.status)|$($au.body.data.aiApproved)|$($au.body.data.aiPending)|$($au.body.data.aiWithData)|$($au.body.data.aiFlagRate)|$($au.body.data.minDiscrimination)|$(@($au.body.data.reviewFlags) -join ',')" '200|1|0|0||30|weakDiscrimination,suspectKey,tooEasy' 'audit view'
    Expect (Call 'GET' "/web/subjects/$subject/ai/question-audit" $tokenS).status 403 'audit student'
    $us = Call 'GET' '/web/ai/usage' $tokenA
    $qd = $us.body.data.questionDrafts
    Expect "$($qd.calls)|$($qd.created)|$($qd.approved)|$($qd.discarded)|$($qd.pending)|$($qd.costUsd)" '3|2|1|1|0|0.0984' 'usage questionDrafts'
    Expect "$($us.body.data.calls)|$(@($us.body.data.byModel)[0].calls)" '3|3' 'usage calls count batches, not rows'
    Pass 'câu đã duyệt được chọn; hậu kiểm theo môn; chi phí tháng tách riêng'

    Write-Output 'TOBE_T29_BLUEPRINT_SMOKE=PASS'
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@("'$seed'", "'$editor'", "'$admin'") + ($takers | ForEach-Object { "'$_'" })) -join ','
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users);"
    foreach ($e in @($exam, $examPub, $examOld) | Where-Object { $_ -gt 0 }) {
        Clean "DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$e); DELETE dbo.ExamAttempts WHERE ExamId=$e;
          DELETE dbo.ExamSchedules WHERE ExamId=$e; DELETE dbo.ExamBlueprints WHERE ExamId=$e;
          DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$e); DELETE dbo.ExamDetails WHERE ExamId=$e; DELETE dbo.Exams WHERE Id=$e;" }
    Clean "DELETE dbo.AiArtifacts WHERE CreatedBy IN ($users) OR ReviewedBy IN ($users);"
    foreach ($s in @($subject, $subject2) | Where-Object { $_ -gt 0 }) {
        Clean "DELETE am FROM dbo.AnswerMisconceptions am JOIN dbo.Answers a ON a.Id=am.AnswerId JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$s;
          DELETE dbo.Misconceptions WHERE SubjectId=$s;
          DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$s;
          DELETE dbo.Questions WHERE SubjectId=$s; DELETE dbo.QuestionGroups WHERE SubjectId=$s; DELETE dbo.Chapters WHERE SubjectId=$s; DELETE dbo.Subjects WHERE Id=$s;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't29seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
