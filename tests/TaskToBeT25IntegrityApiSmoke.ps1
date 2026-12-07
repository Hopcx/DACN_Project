# To-be T25 - Nhat ky liem chinh + khoa phien: muc bao mat lich, dai mang phong may, khoa phien (hash), su kien trinh duyet,
#   co "Can xem", giam sat lop (giao vien), dong thoi gian, cho lam tiep tren thiet bi moi, de nghi huy, danh sach admin, Excel.
param([string]$Database = 'ProjectDACN_Task04Task09_Test', [string]$BaseUrl = 'https://localhost:7242')
# Chạy từ thư mục gốc DACN_Project khi API (Development) trỏ vào DB bản sao đã áp migration T25. Chỉ ghi bản sao; dọn trong finally.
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
function Call([string]$method, [string]$url, [string]$token = '', $json = $null, [string]$key = $null) {
    $p = @{ Uri = "$BaseUrl$url"; Method = $method; SkipCertificateCheck = $true; SkipHttpErrorCheck = $true; Headers = @{} }
    if ($token) { $p.Headers.Authorization = "Bearer $token" }
    if ($key) { $p.Headers['X-Attempt-Session'] = $key }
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
      SELECT '$id',N'T25 $name',N't25$name$tag',N't25$name$tag@example.invalid',PasswordHash,$level,1,SYSUTCDATETIME(),'2000-01-01',N'QA',1 FROM dbo.Users WHERE Id='$seed';" | Out-Null
    return "t25$name$tag@example.invalid"
}
function LoginToken([string]$email) { return [string](Auth 'login' @{ keyword = $email; password = $password }).body.data.accessToken }
function Sha([string]$text) { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text))).ToLowerInvariant() }
function Events([Guid]$attempt, [string]$kind) { return [int](Sql "SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$attempt' AND Kind=N'$kind';") }
function Flags([Guid]$attempt) { return Sql "SELECT ISNULL(IntegrityFlags,N'') FROM dbo.ExamAttempts WHERE Id='$attempt';" }
function Answer($state) { return @{ revision = $state.revision; answers = @(@{ questionId = @($state.questions)[0].id; selectedAnswerIds = @(@(@($state.questions)[0].options)[0].id) }) } }

$seed = [Guid]::Empty; $student1 = [Guid]::NewGuid(); $teacher = [Guid]::NewGuid(); $teacher2 = [Guid]::NewGuid(); $admin = [Guid]::NewGuid(); $mail = $null
$subject = 0; $exam = 0; $class = 0; $room = 0
try {
    $email = "t25seed$tag@example.invalid"
    Expect (Auth 'register' @{ fullName = 'T25 s0'; userName = "t25seed$tag"; email = $email; password = $password; address = 'QA'; dateOfBirth = '2000-01-01T00:00:00Z'; sex = $true }).status 202 'register'
    $mail = Get-ChildItem Project.Api/.maildrop -Filter 'verify-*.txt' | Sort-Object LastWriteTimeUtc -Descending |
        Where-Object { (Get-Content $_.FullName -Raw).Contains("To: $email") } | Select-Object -First 1
    Expect (Auth 'verify-email' @{ token = [Uri]::UnescapeDataString([regex]::Match((Get-Content $mail.FullName -Raw), '#token=([^\s]+)').Groups[1].Value) }).status 200 'verify'
    $login = Auth 'login' @{ keyword = $email; password = $password }
    $seed = [Guid]$login.body.data.userId; $tokenS0 = [string]$login.body.data.accessToken
    $tokenS1 = LoginToken (CloneUser $student1 4 's1' $seed)
    $tokenT = LoginToken (CloneUser $teacher 3 'teacher' $seed)
    $tokenT2 = LoginToken (CloneUser $teacher2 3 'other' $seed)
    $tokenA = LoginToken (CloneUser $admin 1 'admin' $seed)

    # Một câu (OK/D1). Lớp của T: S0, S1. Phòng R (chưa khai dải mạng). sN: mức 0 đang mở; sL: mức 1, phòng R, đang mở;
    # sD: nháp tương lai để thử đổi mức; sOther: lịch không thuộc lớp.
    $ids = Sql @"
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @user uniqueidentifier='$admin';
INSERT dbo.Subjects(Name,Status) VALUES (N'T25 mon $tag',1); DECLARE @s int=SCOPE_IDENTITY();
INSERT dbo.Questions(Content,CreatedDate,Status,SubjectId,QuestionTypeId,QuestionLevelId) VALUES (N'T25 $tag cau 1',SYSUTCDATETIME(),1,@s,2,1);
DECLARE @q int=SCOPE_IDENTITY();
INSERT dbo.Answers(QuestionId,Content,IsCorrect,Status) VALUES (@q,N'OK',1,1),(@q,N'D1',0,1);
INSERT dbo.Exams(Name,SubjectId,NumberOfQuestions,NumberOfRepeat,Status,MaximmumMark,PassMark,Duration,AllowViewResult)
VALUES(N'T25 de $tag',@s,1,3,1,1,1,30,1); DECLARE @e int=SCOPE_IDENTITY();
INSERT dbo.ExamDetails(ExamId,Code,Status,CreateDate,CreateBy,UpdateDate,UpdateBy) VALUES(@e,N'T25',1,SYSUTCDATETIME(),@user,SYSUTCDATETIME(),@user);
INSERT dbo.ExamDetailQuestions(ExamDetailId,QuestionId,Point) VALUES (SCOPE_IDENTITY(),@q,1);
INSERT dbo.Classes(Name,ClassCode,Capacity,TeacherId,SubjectId,Status) VALUES(N'T25 $tag',N'T25-$tag',10,'$teacher',@s,1);
DECLARE @class int=SCOPE_IDENTITY();
INSERT dbo.ClassUsers(ClassId,UserId,Status) VALUES (@class,'$seed',1),(@class,'$student1',1);
INSERT dbo.Rooms(Name,Capacity,Address,Status) VALUES (N'T25 phong $tag',30,N'QA',1); DECLARE @r int=SCOPE_IDENTITY();
DECLARE @open datetime2=DATEADD(minute,-1,SYSUTCDATETIME()), @close datetime2=DATEADD(minute,40,SYSUTCDATETIME());
INSERT dbo.ExamSchedules(ExamId,Title,StartTime,EndTime,Status,IsTimeUtc,SecurityLevel,RoomId) VALUES
  (@e,N'T25 sN',@open,@close,1,1,0,NULL),(@e,N'T25 sL',@open,@close,1,1,1,@r),
  (@e,N'T25 sD',DATEADD(day,5,SYSUTCDATETIME()),DATEADD(day,6,SYSUTCDATETIME()),2,1,0,NULL),(@e,N'T25 sOther',@open,@close,1,1,0,NULL);
INSERT dbo.ClassExamSchedule(ClassId,ExamScheduleId) SELECT @class,Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title<>N'T25 sOther';
COMMIT;
SELECT CONCAT(@s,'|',@e,'|',@class,'|',@r,'|',(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25 sN'),'|',
  (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25 sL'),'|',(SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25 sD'),'|',
  (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=@e AND Title=N'T25 sOther'));
"@
    $p = $ids.Split('|'); $subject = [int]$p[0]; $exam = [int]$p[1]; $class = [int]$p[2]; $room = [int]$p[3]
    $sN = [int]$p[4]; $sL = [int]$p[5]; $sD = [int]$p[6]; $sOther = [int]$p[7]

    Write-Output '== Mức bảo mật lịch (Q25-1)'
    $start = (Get-Date).ToUniversalTime().AddDays(5).ToString('yyyy-MM-ddTHH:mm:ssZ'); $end = (Get-Date).ToUniversalTime().AddDays(6).ToString('yyyy-MM-ddTHH:mm:ssZ')
    $dto = @{ examId = $exam; title = 'T25 sD'; startTime = $start; endTime = $end; status = 2; subjectId = $subject; roomId = $null; securityLevel = 2 }
    Expect (Call 'PUT' "/web/exam-schedules/$sD" $tokenA $dto).status 400 'level 2 rejected'
    $dto.securityLevel = 1; $up = Call 'PUT' "/web/exam-schedules/$sD" $tokenA $dto
    Expect "$($up.status)|$($up.body.data.securityLevel)" '200|1' 'level 1 saved'
    $dto.Remove('securityLevel'); $up = Call 'PUT' "/web/exam-schedules/$sD" $tokenA $dto
    Expect "$($up.status)|$($up.body.data.securityLevel)" '200|1' 'null keeps level'
    $mine = @((Call 'GET' '/web/student/schedules' $tokenS0).body.data | Where-Object id -eq $sL)[0]
    Expect "$($mine.securityLevel)" '1' 'student schedule list shows level'
    Pass '400 mức lạ; lưu mức 1; null giữ nguyên; học viên thấy mức của lịch'

    Write-Output '== Dải mạng phòng máy (Q25-5)'
    $net = "/web/rooms/$room/networks"
    Expect (Call 'GET' $net $tokenS0).status 403 'student'
    Expect (Call 'PUT' $net $tokenA @{ allowedNetworks = '10.0.0.0/33' }).status 400 'bad prefix'
    Expect (Call 'PUT' $net $tokenA @{ allowedNetworks = '0.0.0.0/0' }).status 400 '/0'
    $nr = Call 'PUT' $net $tokenA @{ allowedNetworks = "10.9.9.7/24`n10.9.9.5" }
    Expect "$($nr.status)|$($nr.body.data.allowedNetworks)" '200|10.9.9.0/24, 10.9.9.5/32' 'normalized'
    $ng = Call 'GET' $net $tokenA
    Expect "$($ng.status)|$($ng.body.data.allowedNetworks)|$([bool]$ng.body.data.yourIp)" '200|10.9.9.0/24, 10.9.9.5/32|True' 'get + yourIp'
    Expect (Call 'PUT' $net $tokenA @{ allowedNetworks = '' }).status 200 'clear'
    Expect (Sql "SELECT CONCAT(ISNULL(AllowedNetworks,N'null'),'|',(SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$admin' AND Action=N'room.networks'))
      FROM dbo.Rooms WHERE Id=$room;") 'null|2' 'db + audit'
    Pass '403 học viên; 400 CIDR sai; chuẩn hóa; xóa = không giới hạn; audit'

    Write-Output '== Mức 0: khóa phiên chỉ ghi nhận (Q25-4)'
    $st = Call 'POST' "/web/exam-schedules/$sN/attempts" $tokenS0 @{ noticeAcknowledged = $true }
    $aN = [Guid]$st.body.data.attemptId; $k0 = [string]$st.body.data.sessionKey
    Expect "$($st.status)|$($st.body.data.securityLevel)|$($k0.Length -ge 40)" '200|0|True' 'start issues key'
    Expect (Sql "SELECT CONCAT(SessionKeyHash,'|',CASE WHEN LastIp IS NULL THEN 'noip' ELSE 'ip' END) FROM dbo.ExamAttempts WHERE Id='$aN';") "$(Sha $k0)|ip" 'only hash stored'
    Expect (Sql "SELECT JSON_VALUE(DetailJson,'$.noticeAcknowledged') FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$aN' AND Kind=N'start';") 'true' 'notice ack recorded'
    $again = Call 'POST' "/web/exam-schedules/$sN/attempts" $tokenS0 $null $k0
    Expect "$($again.status)|$($again.body.data.attemptId)|$($again.body.data.sessionKey)" "200|$aN|" 'reopen same device: no new key'
    $sv = Call 'PUT' "/web/attempts/$aN/answers" $tokenS0 (Answer $st.body.data) $k0
    Expect $sv.status 200 'save with key'
    $sv2 = Call 'PUT' "/web/attempts/$aN/answers" $tokenS0 (Answer $sv.body.data)
    Expect "$($sv2.status)|$(Events $aN 'otherDevice')|$(Events $aN 'save')" '200|0|1' 'no header = old client (no event); save throttled'
    # FE hiện tại luôn gửi header; trình duyệt chưa có khóa gửi "none" → nhận ra thiết bị khác (review T25 #3)
    $other = Call 'GET' "/web/attempts/$aN" $tokenS0 $null 'none'
    $k0b = [string]$other.body.data.sessionKey
    Expect "$($other.status)|$($k0b.Length -ge 40)|$(Events $aN 'otherDevice')|$(Flags $aN)" '200|True|1|otherDevice' 'level 0 browser without key ("none"): event + new key'
    Expect (Call 'PUT' "/web/attempts/$aN/answers" $tokenS0 (Answer $sv2.body.data) $k0).status 200 'old device still saves at level 0'
    Pass 'khóa chỉ lưu hash; mở lại cùng máy; client cũ không bị coi là máy khác; máy khác → sự kiện + khóa mới'

    Write-Output '== Sự kiện trình duyệt (Q25-2)'
    $e1 = [Guid]::NewGuid(); $e2 = [Guid]::NewGuid(); $e3 = [Guid]::NewGuid()
    $batch = @{ events = @(@{ eventId = $e1; kind = 'paste'; length = 42; at = (Get-Date).ToUniversalTime().ToString('o') },
        @{ eventId = $e2; kind = 'visible'; durationMs = 70000 }, @{ eventId = $e3; kind = 'keylogger' }) }
    $ev = Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS0 $batch
    Expect "$($ev.status)|$($ev.body.data.accepted)|$($ev.body.data.ignored)" '200|2|1' 'accepted 2, ignored unknown kind'
    $ev2 = Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS0 $batch
    Expect "$($ev2.status)|$($ev2.body.data.accepted)|$($ev2.body.data.duplicate)" '200|0|2' 'dedupe by eventId'
    $big = @{ events = @(1..51 | ForEach-Object { @{ eventId = [Guid]::NewGuid(); kind = 'blur' } }) }
    Expect (Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS0 $big).status 400 'batch > 50'
    Expect (Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS1 $batch).status 404 'not owner'
    Expect (Sql "SELECT CONCAT(DetailJson,'|',ClientEventCount) FROM dbo.AttemptIntegrityEvents e JOIN dbo.ExamAttempts a ON a.Id=e.AttemptId WHERE e.EventId='$e1';") '{"length":42}|2' 'only length stored'
    $hid = [Guid]::NewGuid()
    Expect (Call 'POST' "/web/attempts/$aN/visibility-hidden" $tokenS0 @{ eventId = $hid }).status 200 'visibility hidden'
    Expect (Sql "SELECT COUNT(*) FROM dbo.AttemptIntegrityEvents WHERE AttemptId='$aN' AND Kind=N'hidden' AND EventId='$hid';") '1' 'hidden mirrored'
    Expect (Flags $aN) 'hiddenTime,otherDevice,paste' 'flags: hidden 70s, other device, paste'
    Pass 'lọc loại, trùng, ≤ 50, chủ lượt; chỉ độ dài; hidden ghi kèm; cờ hiddenTime/paste'

    Write-Output '== Nộp + sự kiện muộn'
    $cur = (Call 'GET' "/web/attempts/$aN" $tokenS0 $null $k0b).body.data
    $sub = Call 'POST' "/web/attempts/$aN/submit" $tokenS0 @{ revision = $cur.revision } $k0b
    Expect "$($sub.status)|$($sub.body.data.state)|$(Events $aN 'submitted')" '200|submitted|1' 'submit + event'
    Expect (Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS0 @{ events = @(@{ eventId = [Guid]::NewGuid(); kind = 'online' }) }).body.data.accepted 1 'late event within 5 min'
    Sql "UPDATE dbo.ExamAttempts SET FinishedAtUtc=DATEADD(minute,-10,SYSUTCDATETIME()) WHERE Id='$aN';" | Out-Null
    Expect (Call 'POST' "/web/attempts/$aN/integrity-events" $tokenS0 @{ events = @(@{ eventId = [Guid]::NewGuid(); kind = 'online' }) }).status 409 'too late'
    $dto2 = @{ examId = $exam; title = 'T25 sN'; startTime = (Sql "SELECT FORMAT(StartTime,'yyyy-MM-ddTHH:mm:ssZ') FROM dbo.ExamSchedules WHERE Id=$sN;");
        endTime = (Sql "SELECT FORMAT(EndTime,'yyyy-MM-ddTHH:mm:ssZ') FROM dbo.ExamSchedules WHERE Id=$sN;"); status = 1; subjectId = $subject; roomId = $null; securityLevel = 1 }
    Expect (Call 'PUT' "/web/exam-schedules/$sN" $tokenA $dto2).status 409 'level locked once attempts exist'
    Pass 'nộp ghi sự kiện; nhận muộn ≤ 5 phút; 409 sau đó; khóa đổi mức khi đã có lượt'

    Write-Output '== Mức 1: khóa thiết bị + IP phòng máy (Q25-4, Q25-5)'
    $s1 = Call 'POST' "/web/exam-schedules/$sL/attempts" $tokenS1 @{ noticeAcknowledged = $true }
    $aL = [Guid]$s1.body.data.attemptId; $k1 = [string]$s1.body.data.sessionKey
    Expect "$($s1.status)|$($s1.body.data.securityLevel)" '200|1' 'lab start'
    $lk = Call 'GET' "/web/attempts/$aL" $tokenS1
    Expect "$($lk.status)|$($lk.body.message)" '409|ATTEMPT_SESSION_LOCKED' 'no key → locked'
    Expect (Call 'PUT' "/web/attempts/$aL/answers" $tokenS1 (Answer $s1.body.data) 'sai').status 409 'wrong key → locked'
    Expect (Call 'POST' "/web/exam-schedules/$sL/attempts" $tokenS1 $null 'sai').status 409 'reopen elsewhere → locked'
    $ok = Call 'PUT' "/web/attempts/$aL/answers" $tokenS1 (Answer $s1.body.data) $k1
    Expect "$($ok.status)|$(Events $aL 'otherDevice')" '200|1' 'own device saves; otherDevice throttled to 1'
    # Review T25 #5: phòng đang có lượt Phòng máy làm dở → đổi dải mạng phải xác nhận force
    $busy = Call 'PUT' $net $tokenA @{ allowedNetworks = '10.123.0.0/16' }
    Expect "$($busy.status)|$($busy.body.message)|$($busy.body.data.inProgressAttempts)|$(Sql "SELECT ISNULL(AllowedNetworks,N'null') FROM dbo.Rooms WHERE Id=$room;")" '409|ROOM_IN_USE_BY_LAB_EXAM|1|null' 'live lab exam: confirm needed'
    Expect (Call 'PUT' $net $tokenA @{ allowedNetworks = '10.123.0.0/16'; force = $true }).status 200 'force saves'
    $ip = Call 'PUT' "/web/attempts/$aL/answers" $tokenS1 (Answer $ok.body.data) $k1
    $ip2 = Call 'POST' "/web/attempts/$aL/submit" $tokenS1 @{ revision = $ok.body.data.revision } $k1
    Expect "$($ip.status)|$($ip.body.message)|$($ip2.status)|$(Events $aL 'ipBlocked')" '403|IP_NOT_ALLOWED|403|1' 'outside range blocked; event throttled'
    Expect (Flags $aL) 'otherDevice,ipOutside' 'lab flags'
    Expect "$((Call 'POST' "/web/exam-schedules/$sL/attempts" $tokenS0 @{ noticeAcknowledged = $true }).status)|$(Sql "SELECT COUNT(*) FROM dbo.ExamAttempts WHERE ExamScheduleId=$sL AND UserId='$seed';")" '403|0' 'new start outside range: no attempt'
    Sql "UPDATE dbo.Rooms SET AllowedNetworks=N'127.0.0.0/8, ::1/128' WHERE Id=$room;" | Out-Null
    Expect (Call 'PUT' "/web/attempts/$aL/answers" $tokenS1 (Answer $ok.body.data) $k1).status 200 'inside range ok'
    Pass '409 khóa (thiếu/sai khóa, mở lại nơi khác); 403 IP ngoài dải (start/lưu/nộp), sự kiện gộp; trong dải OK'

    Write-Output '== Cho làm tiếp trên thiết bị mới (giáo viên)'
    Expect (Call 'POST' "/web/integrity/attempts/$aL/rebind" $tokenT2 @{ reason = 'x' }).status 404 'other teacher'
    Expect (Call 'POST' "/web/integrity/attempts/$aL/rebind" $tokenS1 @{ reason = 'x' }).status 403 'student'
    Expect (Call 'POST' "/web/integrity/attempts/$aL/rebind" $tokenT @{ reason = 'May hong' }).status 200 'rebind'
    Expect (Sql "SELECT CONCAT(ISNULL(SessionKeyHash,N'null'),'|',(SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'integrity.rebind'))
      FROM dbo.ExamAttempts WHERE Id='$aL';") 'null|1' 'hash cleared + audit'
    Expect (Call 'PUT' "/web/attempts/$aL/answers" $tokenS1 (Answer $ok.body.data) $k1).status 409 'old key no longer saves'
    $nd = Call 'GET' "/web/attempts/$aL" $tokenS1
    $k2 = [string]$nd.body.data.sessionKey
    Expect "$($nd.status)|$($k2.Length -ge 40)|$(Events $aL 'rebound')|$(Events $aL 'start')" '200|True|1|2' 'new device gets key'
    $cur = (Call 'GET' "/web/attempts/$aL" $tokenS1 $null $k2).body.data
    Expect (Call 'POST' "/web/attempts/$aL/submit" $tokenS1 @{ revision = $cur.revision } $k2).status 200 'submit on new device'
    Expect (Call 'POST' "/web/integrity/attempts/$aL/rebind" $tokenT @{}).status 409 'rebind finished → 409'
    Pass 'chỉ GV lớp; gỡ khóa + audit; khóa cũ hết hiệu lực; máy mới nhận khóa và nộp được'

    Write-Output '== Giới hạn tần suất sự kiện (review T25 #1)'
    $codes = @(1..35 | ForEach-Object { (Call 'POST' "/web/attempts/$aL/integrity-events" $tokenS1 @{ events = @() }).status })
    Expect "$(@($codes | Where-Object { $_ -eq 429 }).Count -gt 0)|$($codes[0])" 'True|200' '> 30/phút → 429 (trước khi lấy khóa ghi)'
    Pass 'integrity-events giới hạn 30 lần/phút/học viên'

    Write-Output '== Giám sát lớp, dòng thời gian, đề nghị hủy'
    $url = "/web/teacher/classes/$class/integrity"
    Expect (Call 'GET' $url $tokenT2).status 404 'other teacher class'
    Expect (Call 'GET' $url $tokenS0).status 403 'student'
    Expect (Call 'GET' "$url`?scheduleId=$sOther" $tokenT).status 404 'schedule not in class'
    $ci = Call 'GET' $url $tokenT
    $items = @($ci.body.data.items)
    Expect "$($ci.status)|$($items.Count)|$(@($ci.body.data.schedules).Count)|$($ci.body.data.thresholds.tabSwitches)" '200|2|3|3' 'class list'
    Expect "$(@($items | Where-Object needsReview).Count)|$($items[0].needsReview)" '2|True' 'flagged first'
    Expect (@((Call 'GET' "$url`?scheduleId=$sL" $tokenT).body.data.items).Count) 1 'filter by schedule'
    $tl = Call 'GET' "/web/integrity/attempts/$aN" $tokenT
    $kinds = @($tl.body.data.events | ForEach-Object kind)
    Expect "$($tl.status)|$($kinds[0])|$($kinds[-1])|$($tl.body.data.summary.hiddenSeconds)|$($tl.body.data.summary.pastes)" '200|start|online|70|1' 'timeline'
    Expect ((@($tl.body.data.summary.flags)) -join ',') 'hiddenTime,otherDevice,paste' 'timeline flags'
    Expect (Call 'GET' "/web/integrity/attempts/$aN" $tokenT2).status 404 'other teacher timeline'
    Expect (Call 'GET' "/web/integrity/attempts/$aN" $tokenS0).status 403 'student timeline'
    Expect (Call 'POST' "/web/integrity/attempts/$aN/void-request" $tokenT @{ reason = ' ' }).status 400 'reason required'
    Expect (Call 'POST' "/web/integrity/attempts/$aN/void-request" $tokenT @{ reason = 'Dan nhieu' }).status 200 'void request'
    Expect "$(Events $aN 'voidRequested')|$(Sql "SELECT COUNT(*) FROM dbo.Logs WHERE ActorUserId='$teacher' AND Action=N'integrity.voidRequest';")|$(Sql "SELECT COUNT(*) FROM dbo.ExamAttemptSubmissions WHERE ExamAttemptId='$aN' AND VoidedAtUtc IS NULL;")" '1|1|1' 'request only, score unchanged'
    Pass '404/403 quyền; danh sách lớp (cần xem lên đầu, lọc lịch); dòng thời gian + tóm tắt; đề nghị hủy chỉ ghi nhận'

    Write-Output '== Admin: lọc "Cần xem", hủy ghi sự kiện, Excel'
    $ar = Call 'GET' "/web/admin/attempt-reports?classId=$class&needsReview=true" $tokenA
    $row = @($ar.body.data.items | Where-Object attemptId -eq "$aN")[0]
    Expect "$($ar.status)|$($ar.body.data.totalCount)|$($row.needsReview)|$($row.visibilityCount)|$($row.voidRequested)|$((@($row.integrityFlags)) -join ',')" '200|2|True|1|True|hiddenTime,otherDevice,paste' 'admin needsReview'
    Expect (Call 'GET' "/web/admin/attempt-reports?classId=$class&needsReview=false" $tokenA).body.data.totalCount 0 'not needing review'
    Expect (Call 'POST' "/web/admin/attempts/$aN/void" $tokenA @{ reason = 'T25 xac nhan' }).status 200 'admin void'
    Expect (Events $aN 'voided') 1 'voided event'
    Expect (Call 'POST' "/web/integrity/attempts/$aN/void-request" $tokenT @{ reason = 'lai' }).status 409 'already voided'
    $x = Invoke-WebRequest "$BaseUrl/web/teacher/classes/$class/report.xlsx" -Headers @{ Authorization = "Bearer $tokenT" } -SkipCertificateCheck
    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($x.Content))
    $allXml = ($zip.Entries | ForEach-Object { [IO.StreamReader]::new($_.Open()).ReadToEnd() }) -join "`n"
    if ($allXml -notmatch 'Cần xem' -or $allXml -notmatch 'Số lần rời tab') { throw 'xlsx integrity columns' }
    Pass 'lọc needsReview + cột; hủy ghi "voided"; Excel có cột Cần xem / Số lần rời tab'
    Write-Output "TOBE_T25_INTEGRITY_SMOKE=PASS;DB=$Database;TAG=$tag"
}
finally {
    function Clean([string]$query) { try { Sql $query | Out-Null } catch { Write-Warning "Dọn lỗi: $($_.Exception.Message)" } }
    $users = (@($seed, $student1, $teacher, $teacher2, $admin) | ForEach-Object { "'$_'" }) -join ','
    Clean "DELETE dbo.QuestionOutcomes WHERE UserId IN ($users); DELETE dbo.ReviewFlags WHERE UserId IN ($users);"
    if ($exam -gt 0) { Clean "DELETE dbo.AttemptIntegrityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.MediaReferences WHERE SourceId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.ExamAttemptSubmissions WHERE ExamAttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam);
      DELETE dbo.AttemptVisibilityEvents WHERE AttemptId IN (SELECT Id FROM dbo.ExamAttempts WHERE ExamId=$exam); DELETE dbo.ExamAttempts WHERE ExamId=$exam;
      DELETE dbo.ClassExamSchedule WHERE ExamScheduleId IN (SELECT Id FROM dbo.ExamSchedules WHERE ExamId=$exam); DELETE dbo.ExamSchedules WHERE ExamId=$exam;
      DELETE dbo.ExamDetailQuestions WHERE ExamDetailId IN (SELECT Id FROM dbo.ExamDetails WHERE ExamId=$exam); DELETE dbo.ExamDetails WHERE ExamId=$exam;
      DELETE dbo.Exams WHERE Id=$exam;" }
    if ($room -gt 0) { Clean "DELETE dbo.Rooms WHERE Id=$room;" }
    if ($class -gt 0) { Clean "DELETE dbo.ClassUsers WHERE ClassId=$class; DELETE dbo.Classes WHERE Id=$class;" }
    if ($subject -gt 0) { Clean "DELETE a FROM dbo.Answers a JOIN dbo.Questions q ON q.Id=a.QuestionId WHERE q.SubjectId=$subject;
      DELETE dbo.Questions WHERE SubjectId=$subject; DELETE dbo.Subjects WHERE Id=$subject;" }
    Clean "DELETE dbo.Logs WHERE ActorUserId IN ($users); DELETE dbo.UserPermissions WHERE UserId IN ($users); DELETE dbo.RefreshTokens WHERE UserId IN ($users);
      DELETE dbo.EmailVerificationTokens WHERE UserId IN ($users); DELETE dbo.Users WHERE Id IN ($users) OR Email=N't25seed$tag@example.invalid';"
    if ($mail) { Remove-Item -LiteralPath $mail.FullName -ErrorAction SilentlyContinue }
}
