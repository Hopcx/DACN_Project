# Endpoint To-be T1–T24 (cập nhật 06/12/2026)

Bổ sung cho `04-current-endpoints.md`. Mọi route có prefix `/web` và trả envelope `ApiResponse { success, message, data }` (xem `01-http.md`); riêng file tải về và media trả nhị phân.
- **Mã lỗi:** nằm ở `message` khi `success = false`. Đa số là mã trần (`MEDIA_IN_USE`). Một số mã đứng đầu kèm mô tả, dạng `"CODE: mô tả…"` (ví dụ `GROUP_INCOMPLETE`, `NOT_ENOUGH_QUESTIONS_FOR_GROUPS`); FE nên so theo tiền tố.
- **Quyền:** theo policy ASP.NET.
  - `Student` = level 4 hoặc Admin.
  - `Teacher` = level 3 hoặc Admin.
  - `AdminManagement` = level 1.
  - `QuestionManagement` = Admin hoặc quyền 2.
  - `ExamManagement` = Admin hoặc quyền 1.
  - `SubjectManagement`, `QuestionOrSubjectManagement`: xem `05-task2-security.md`.
- **Đối chiếu tự động:** smoke `TOBE_ENDPOINT_DOC` (trong `tests/DependencyInjectionSmoke`) kiểm rằng mọi route `[Http*]` của các controller dưới đây đều có dòng `` `METHOD /web/...` `` trong file này. Chiều ngược lại, mọi gạch đầu dòng bắt đầu bằng route cũng phải ứng với route thật. Thêm hoặc bỏ route thì sửa file này.

## Quy ước chung
- **Snapshot bài làm** (lượt thi/phiên luyện tập) chụp lúc bắt đầu, phiên bản hiện tại là **v8**:
  - v2: lời giải.
  - v3: chương/tag.
  - v4: media.
  - v5: điền ngắn.
  - v6: ghép cặp/nhiều mệnh đề.
  - v7: đoạn dùng chung.
  - v8 (T21): `scoringPolicy` (`allOrNothing` | `partial`) — cách chấm chụp lúc bắt đầu; snapshot cũ = `allOrNothing`.
- **Chấm điểm (T21):** `allOrNothing` = mọi câu đúng/sai cả câu. `partial` = câu nhiều mệnh đề 4 ý theo bảng THPT 2025 (1/2/3/4 ý đúng → 10% / 25% / 50% / 100% điểm câu), số ý khác theo tỉ lệ (làm tròn xuống 2 chữ số); ghép cặp theo tỉ lệ cặp đúng; loại 1–4 vẫn cả câu. Ô bỏ trống = sai, không điểm âm. Bài thi theo `Exams.ScoringPolicy`; luyện tập và thi thử luôn `partial`. `isCorrect` luôn là "đúng hoàn toàn".
- **Thời gian làm câu (T21):** mỗi phần tử `answers[]` khi lưu có thể kèm `timeMs` (ms câu đã hiện trên màn hình, cộng dồn). Âm → 400; server kẹp mỗi câu và tổng theo thời gian thực từ lúc bắt đầu (+5 giây); không gửi → giữ giá trị cũ. Chỉ để phân tích, không ảnh hưởng điểm.
- **Snapshot cũ vẫn đọc được.** Sửa ngân hàng câu hỏi sau khi bắt đầu không làm đổi bài làm.
- **DTO làm bài** không bao giờ chứa đáp án đúng, cờ `isCorrect`, `sourceQuestionId`, `point`, đáp án chấp nhận của câu điền ngắn hay cặp đúng của câu ghép cặp.
  - Loại 4: `options` rỗng.
  - Loại 5: `options` là vế trái; `matches` là vế phải, có Id riêng và đã xáo lúc chụp.
  - Loại 6: `options` là các mệnh đề.
  - Đáp án chỉ xuất hiện ở trang xem lại (sau khi được mở) hoặc ở kết quả "kiểm tra từng câu" của câu đã chốt.
- **Câu trả lời** có dạng `{ questionId, selectedAnswerIds[], text?, items? }`.
  - Loại 4 dùng `text` (≤ 200 ký tự).
  - Loại 5 dùng `items[{ optionId, matchId }]`; loại 6 dùng `items[{ optionId, value }]`.
  - Không gửi trường thừa; trường null không ghi vào JSON.
- **Chấm điểm:** tất cả-hoặc-không cho mọi loại (Q3, Q10b), dùng chung hàm `AnswerGrading`.
- **Media:** URL `/web/media/{id}?t=…` ký HMAC cho đúng người xem và đúng media, hết hạn sau `Media:UrlMinutes` (mặc định 10). Đây là URL bearer: ai có URL đều xem được cho tới khi hết hạn.
- **Đoạn dùng chung (T18):** câu con luôn đi cùng cả đoạn. DTO có `groups[{ id, title, content, media[] }]` và mỗi câu con có `groupId`.

## Ngân hàng câu hỏi (T1–T3, T14, T16–T18)
- `GET /web/questions` — QuestionManagement.
  - Lọc: `textSearch`, `subjectId`, `questionTypeId`, `questionLevelId`, `chapterId`, `tagIds` (lặp tham số, tối đa 50 tag khác nhau). ID ≤ 0 → 400.
  - **Phân trang (T19):** gửi `page` (≥ 1) và/hoặc `pageSize` (1–100, mặc định 20) thì `data` là `{ page, pageSize, totalCount, items }`, sắp theo `id`; sai → 400. Không gửi hai tham số này thì `data` vẫn là mảng toàn bộ câu khớp bộ lọc (tương thích ngược, dùng cho chọn câu con của đoạn).
  - Mỗi câu có `chapterId`, `explanation`, `tagIds`, `mediaCount`, `shortAnswer*` (loại 4), `answers[].matchContent` (loại 5), `groupId`/`groupOrder`/`groupTitle` (T18), `isUsedInExam`.
- `GET /web/questions/{id}` — QuestionManagement.
- `GET /web/questions/subjects` — QuestionManagement.
- `POST /web/questions` — QuestionManagement. Body là `QuestionCreateDto`; kiểm theo loại:
  - Loại 1: Đúng/Sai.
  - Loại 2: 1 đáp án đúng.
  - Loại 3: ≥ 1 đáp án đúng.
  - Loại 4: 1–10 đáp án chấp nhận, mỗi đáp án ≤ 200 ký tự, không trùng sau chuẩn hóa; `shortAnswerIgnoreDiacritics`, `shortAnswerNumeric`, `shortAnswerTolerance` (0..1e9, ≤ 6 chữ số thập phân, chỉ khi bật so số).
  - Loại 5: 2–10 cặp; vế trái và `matchContent` 1–2000 ký tự, không trùng.
  - Loại 6: 2–10 mệnh đề, `isCorrect` = mệnh đề đúng.
  - Sai → 400. Chương (tồn tại, chưa ẩn, cùng môn) và tag (đang hoạt động; riêng khi sửa, tag đã gắn sẵn với câu thì được giữ dù đã ẩn) được kiểm lại trong transaction lưu (T19): chương bị ẩn hoặc tag bị tắt trước khi transaction đọc → 400; ẩn chương/tắt tag sau đó phải chờ transaction lưu xong. Deadlock (chủ yếu hai PUT cùng sửa một câu) → 409 `CONCURRENCY_CONFLICT`.
- `PUT /web/questions/{id}` — QuestionManagement. Thay toàn bộ câu; kiểm như POST.
  - Câu đã vào đề hoặc đã có bài làm → 409.
  - Audit `question.restore` khi câu đang ẩn (255) được lưu với trạng thái 1; còn lại `question.update`.
  - Câu con của đoạn đổi môn → 400.
- `DELETE /web/questions/{id}` — QuestionManagement. Ẩn câu (Status 255).
  - Câu đã dùng hoặc đang thuộc đoạn → 409.
- `GET /web/questions/import/template` — QuestionManagement. Trả file mẫu `.xlsx` gồm 6 cột + cột G `ShortAnswerOptions`.
- `POST /web/questions/import` — QuestionManagement. Form `file` (.xlsx ≤ 2 MB, ≤ 500 dòng).
  - Cột G dạng `nodiacritics;numeric=0.01` (chỉ loại 4).
  - Loại 5: cột Answers dạng `trái => phải; …`, `CorrectIndexes` để trống.
  - Loại 6: `CorrectIndexes` để trống được (mọi mệnh đề sai).
  - Mã lỗi theo dòng: `TYPE_ID`, `ANSWERS`, `CORRECT_INDEXES`, `SHORT_ANSWER_OPTIONS`, `DUPLICATE_FILE`, `DUPLICATE_DB`…
- `GET /web/questions/export` — QuestionManagement. `subjectId` bắt buộc; `questionTypeId` và `questionLevelId` tùy chọn.
  - Câu thuộc đoạn bị bỏ qua, có header `X-Skipped-Grouped`.
  - Mã lỗi: `NO_QUESTIONS`, `ONLY_GROUPED_QUESTIONS`, `EXPORT_TOO_LARGE`; 409 kèm `errors[] { questionId, code, message, content }` theo từng câu (`content` = tối đa 120 ký tự đầu của câu, T19).
  - Có audit `question.export`.
- `GET /web/question-types` — QuestionManagement.
- `GET /web/question-types/{id}` — QuestionManagement.
- `POST /web/question-types` — QuestionManagement.
- `PUT /web/question-types/{id}` — QuestionManagement. Loại hệ thống 1–6 → 409.
- `DELETE /web/question-types/{id}` — QuestionManagement. Loại hệ thống 1–6 → 409.
- `GET /web/chapters` — QuestionOrSubjectManagement.
- `POST /web/chapters` — SubjectManagement.
- `PUT /web/chapters/{id:int}` — SubjectManagement.
- `DELETE /web/chapters/{id:int}` — SubjectManagement.
- `GET /web/tags` — QuestionManagement.
- `POST /web/tags` — QuestionManagement. Trùng sau chuẩn hóa → 409 kèm Id của tag có sẵn.
- `PUT /web/tags/{id:int}` — AdminManagement.
- `DELETE /web/tags/{id:int}` — AdminManagement.

## Media (T14, T15)
- `POST /web/media` — QuestionManagement. Form `file`.
  - Server kiểm magic bytes. Ảnh JPEG/PNG/WebP ≤ 2 MB, ≤ 4096 × 4096 px, không nhận ảnh động. Audio MP3/M4A/OGG ≤ 10 MB.
  - File trùng nội dung (cùng SHA-256) dùng lại bản cũ (`duplicate = true`) và làm mới mốc tải lên.
  - Mã lỗi: `MEDIA_TOO_LARGE` (413), `MEDIA_EMPTY`, `MEDIA_TYPE_NOT_ALLOWED` (sai loại, ảnh động, M4A có video), `MEDIA_CORRUPT`, `MEDIA_DIMENSIONS_TOO_LARGE`.
- `GET /web/media/{id:guid}` — không cần đăng nhập, nhưng phải có `?t=` hợp lệ; token được kiểm ở mọi request, kể cả request Range.
  - Header: `nosniff`, `private, no-store`, CSP sandbox, `same-site`.
  - Mã lỗi: `MEDIA_TOKEN_REQUIRED` (401), 403 khi token sai hoặc hết hạn.
- `GET /web/questions/{questionId:int}/media` — QuestionManagement. Trả `{ locked, maxPerQuestion, maxAudioPerQuestion, items[] }`.
- `POST /web/questions/{questionId:int}/media` — QuestionManagement. Body `{ mediaId }`.
  - Tối đa 5 file, trong đó ≤ 1 audio: `MEDIA_LIMIT_REACHED`, `MEDIA_AUDIO_LIMIT_REACHED`.
  - `MEDIA_ALREADY_ATTACHED`; câu bị khóa → `QUESTION_LOCKED`.
- `DELETE /web/questions/{questionId:int}/media/{mediaId:guid}` — QuestionManagement.
- `GET /web/admin/media/orphans` — AdminManagement. Phân trang.
  - Media mồ côi là media không được câu hỏi, đoạn hay snapshot nào tham chiếu, và đã tải lên ≥ 24 giờ.
- `DELETE /web/admin/media/{id:guid}` — AdminManagement.
  - Mã lỗi: `MEDIA_IN_USE` (409), `MEDIA_TOO_RECENT` (409), `MEDIA_NOT_FOUND` (404).
  - Xóa dòng và file; có audit `media.delete`.

## Đoạn dùng chung (T18)
- `GET /web/question-groups` — QuestionManagement. Tham số `subjectId` và `includeHidden`. Mỗi đoạn có `questionCount`, `mediaCount`, `locked`.
- `GET /web/question-groups/{id:int}` — QuestionManagement. Trả câu con theo thứ tự, media (URL ký) và `locked`.
- `POST /web/question-groups` — QuestionManagement. Body `{ subjectId, title (≤ 200), content (≤ 8000), questionIds[2..10] }`.
  - Câu cùng môn, chưa xóa.
  - Mã lỗi: `QUESTION_IN_OTHER_GROUP` (409), `QUESTION_LOCKED` (409).
- `PUT /web/question-groups/{id:int}` — QuestionManagement. Thay toàn bộ thành viên theo thứ tự.
  - Đoạn có câu con đã vào đề hoặc đã có bài làm → `GROUP_LOCKED` (409).
- `PUT /web/question-groups/{id:int}/status` — QuestionManagement. Body `{ status: 0|1 }`; luôn được, kể cả khi đoạn bị khóa.
- `DELETE /web/question-groups/{id:int}` — QuestionManagement. Câu con trở thành câu lẻ; `GROUP_LOCKED`.
- `POST /web/question-groups/{id:int}/media` — QuestionManagement. Giới hạn như media của câu hỏi; `GROUP_LOCKED`.
- `DELETE /web/question-groups/{id:int}/media/{mediaId:guid}` — QuestionManagement.
- Chạy đồng thời gây deadlock SQL → 409 `CONCURRENCY_CONFLICT`.

## Bài thi và mã đề
- `GET /web/exams` — ExamManagement.
- `GET /web/exams/{id}` — ExamManagement.
- `POST /web/exams` — ExamManagement. Body có `scoringPolicy` (0 = chấm cả câu, mặc định; 1 = chấm từng phần); giá trị khác → 400.
- `PUT /web/exams/{id}` — ExamManagement. Đổi `scoringPolicy` khi bài thi đã có lượt làm bài → 409.
- `DELETE /web/exams/{id}` — ExamManagement.
- `GET /web/exams/subjects` — ExamManagement.
- `GET /web/exams/{id:int}/question-options` — ExamManagement. Có `groupId`/`groupOrder`/`groupTitle`; ẩn câu con của đoạn đang ẩn hoặc đoạn còn câu con bị ẩn.
- `GET /web/exams/{id:int}/variants` — ExamManagement.
- `GET /web/exams/{id:int}/variants/{variantId:int}` — ExamManagement.
- `POST /web/exams/{id:int}/variants` — ExamManagement. Body `{ code, status, questionIds[], randomSelections[{ questionLevelId?, count }] }`.
  - Tổng số câu phải bằng `NumberOfQuestions`.
  - Mã lỗi T18:
    - `GROUP_INCOMPLETE` (400): chọn tay thiếu câu con của đoạn.
    - `NOT_ENOUGH_QUESTIONS_FOR_GROUPS` (409): không ghép được đúng số câu từ câu lẻ và đoạn; một đoạn khớp luật mức độ chỉ khi mọi câu con cùng mức độ.
  - Câu con được xếp liền nhau. Deadlock → `CONCURRENCY_CONFLICT`.
- `PUT /web/exams/{id:int}/variants/{variantId:int}` — ExamManagement. Như trên; mã đề đã công khai hoặc đã có lượt thi → 409.

## Làm bài thi (học viên, T4, T8, T15–T18)
- `POST /web/exam-schedules/{scheduleId:int}/attempts` — Student. Bắt đầu hoặc tiếp tục lượt thi.
  - Chụp snapshot v8 (kèm cách chấm của bài thi) và ghi `MediaReferences` (gồm media của đoạn).
  - Trả trạng thái lượt gồm `questions`, `groups`, `savedAnswers` và `revision`.
- `GET /web/attempts/mine` — Student.
- `GET /web/attempts/{id:guid}` — Student, chỉ chủ lượt. Câu hỏi, `groups` và URL media chỉ có khi đang làm.
- `PUT /web/attempts/{id:guid}/answers` — Student. Body `{ revision, answers[] }`. Sai dạng → 400; lệch revision → `CONCURRENCY_CONFLICT`.
- `POST /web/attempts/{id:guid}/submit` — Student. Idempotent.
- `GET /web/attempts/{id:guid}/review` — Student.
  - Chỉ khi lượt đã chốt, không bị hủy, `AllowViewResult` và lịch đã kết thúc. Ngược lại: `ATTEMPT_VOIDED`, `ATTEMPT_NOT_FINALIZED`, `RESULT_NOT_RELEASED`, `REVIEW_NOT_RELEASED`.
  - Mỗi câu có `selectedAnswerIds`, `isCorrect`, `options[].isCorrect`/`matchId`/`matchContent`, `text`/`acceptedAnswers` (loại 4), `items`/`correctItems`/`matches` (loại 5–6), `explanation`, `media` và `groupId`; kèm `groups`. T21: thêm `scoreFraction` (0–1), `point`, `earnedPoints` (làm tròn 2 chữ số), `timeMs`; response có `scoringPolicy`.
- `GET /web/attempts/{id:guid}/visibility-count` — Student.
- `POST /web/attempts/{id:guid}/visibility-hidden` — Student.
- `GET /web/review-flags` — Student. Đánh dấu câu khi xem lại (T8). Query `sourceKind=exam|practice&sourceId`; trả `questionIds` theo thứ tự snapshot.
- `PUT /web/review-flags` — Student. Body `{ sourceKind, sourceId, questionId }`; idempotent. Với `practice`, lấy app lock theo học viên như khi bỏ phiên.
- `DELETE /web/review-flags` — Student. Query `sourceKind&sourceId&questionId`; idempotent.
  - Mã lỗi chung: 400 khi `sourceKind`/`sourceId` sai; `REVIEW_FLAG_SOURCE_NOT_FOUND` (404) khi không phải chủ nguồn, lượt thi ngoài lớp đang hoạt động, hoặc phiên đã bị bỏ; `REVIEW_FLAG_QUESTION_INVALID` (400, chỉ PUT) khi câu không có trong snapshot.

## Luyện tập và thi thử (T5–T7, T9, T16–T18)
- `GET /web/student/practice/options` — Student. Trả các môn của lớp đã duyệt.
  - `questionCount` của môn, chương, mức độ, tag được đếm theo đơn vị (đoạn chỉ tính khi đủ câu con).
  - `hasGroups` cho biết môn có đoạn dùng chung.
- `POST /web/student/practice` — Student. Body `{ subjectId, questionCount 1–50, chapterIds?, questionLevelIds?, tagIds?, revealMode: end|perQuestion, kind: practice|mock, durationMinutes? }`. T23: thêm `cbm` (bool, mặc định false; Thi thử không nhận). Phiên có `cbmScore` (điểm LAPT) ở trạng thái, kết quả nộp, lịch sử và xem lại; câu xem lại có `confidence`.
  - Thi thử: bắt buộc `durationMinutes` 5–180, chỉ có `revealMode = end`.
  - Số câu thực tế có thể vượt yêu cầu để không cắt đoạn, tối đa 59.
  - Mã lỗi: `PRACTICE_NOT_ENOUGH_QUESTIONS` (409, kèm `available`), `QUESTION_GROUPS_CHANGED` (409), giới hạn số phiên đang mở (409).
- `GET /web/student/practice/mine` — Student. Phân trang `page`/`pageSize`; mỗi phiên có `state` (`expired` = thi thử quá hạn chưa chốt), `checkedCount` và `durationSeconds`: đã nộp = nộp − tạo; `expired` = hạn − tạo (đúng thời lượng được cấp, T19); đang làm = null.
- `GET /web/student/practice/{id:guid}` — Student, chỉ chủ phiên. Trả `questions`, `groups`, `answers` và `checked`.
- `PUT /web/student/practice/{id:guid}/answers` — Student. Câu đã chốt bị đổi → `PRACTICE_QUESTION_LOCKED`.
- `POST /web/student/practice/{id:guid}/questions/{questionId:guid}/check` — Student. T21: kết quả có `scoreFraction`. Chỉ cho `perQuestion`, nếu không → `PRACTICE_CHECK_NOT_ALLOWED`. T23: phiên CBM phải gửi `confidence` 1–3, thiếu → 400 `CBM_CONFIDENCE_REQUIRED`.
  - Body `{ revision, selectedAnswerIds?, text?, items? }`; trống → `INVALID_SELECTION`.
  - Kết quả có `isCorrect`, `correctAnswerIds`, `acceptedAnswers`, `correctItems` và `explanation`.
- `POST /web/student/practice/{id:guid}/finish` — Student.
- `GET /web/student/practice/{id:guid}/review` — Student. Chỉ khi phiên đã nộp. T21: mỗi câu có `scoreFraction`, `timeMs`; phiên có `score`.
- `POST /web/student/practice/{id:guid}/retry` — Student. Chụp lại cùng các câu gốc từ ngân hàng hiện tại; giữ đoạn khi còn đủ câu con.
- `DELETE /web/student/practice/{id:guid}` — Student. Bỏ phiên đang làm và xóa `MediaReferences` của phiên.
- `POST /web/student/practice/review` — Student. T23: phiên ôn tập (Kind `review`, luôn `perQuestion`, không giới hạn giờ) của một môn. Body `{ subjectId, ahead?, cbm? }`. Lấy thẻ đến hạn (hạn ≤ hết hôm nay giờ VN; câu trong sổ trước, rồi hạn sớm nhất) — `ahead` = thẻ chưa đến hạn, hạn gần nhất — tới 20 thẻ; câu thuộc đoạn dùng chung kéo cả đoạn (≤ 59 câu). Dùng chung giới hạn 3 phiên với luyện tập. Không có thẻ → 409 `REVIEW_NOTHING_DUE` / `REVIEW_NOTHING_AHEAD`.
- Mọi phiên luyện tập/thi thử/ôn tập đã chốt được áp vào thẻ ôn (T23): câu có thẻ → một lần ôn FSRS-6; câu sai/đúng một phần chưa có thẻ → tạo thẻ và vào sổ lỗi sai. Outcome của phiên ôn có `SourceKind` = `review` (tính vào phân tích học viên, `bySource.review`).
- `GET /web/student/review/overview` — Student. T23: theo môn được luyện: `dueCount`, `dueNotebookCount`, `aheadCount`, `notebookCount`, `cardCount`, `nextExamAtUtc` (lịch thi sắp tới gần nhất), `forecast` (7 số: hôm nay rồi 6 ngày tới, giờ VN). Số đến hạn/ôn trước/dự báo chỉ đếm thẻ chọn được vào phiên ôn (câu thuộc đoạn: đoạn hoạt động, không có câu con đang ẩn) — cùng tiêu chí với `POST practice/review`. Mỗi lần đọc áp tối đa 50 nguồn, phần còn lại áp ở lần sau. Trước đó áp các nguồn chưa áp: lượt thi đã được xem lại và lịch sử 90 ngày.
- `GET /web/student/review/notebook` — Student. T23: câu đang trong sổ lỗi sai. Lọc `subjectId`, `chapterId`, `reason` (mã lý do hoặc `none`), `source` (`exam` | `practice`), phân trang `page`/`pageSize` ≤ 50. Mỗi dòng: nội dung, chương, `origin` (`wrong`|`manual`), `reasonCode`, `note`, `wrongCount`, `lastWrongAtUtc`, `lastWrongSourceKind`, `correctStreak`, `dueAtUtc`. Kèm `chapters` (bộ lọc), `reasons` và `serverNow`. `source=practice` = lần sai gần nhất ở luyện tập/thi thử/ôn tập (câu tự thêm chưa sai lại không thuộc nguồn nào). Kết quả bài thi đến muộn (thẻ đã ôn sau lúc thi) không đổi FSRS nhưng câu sai vẫn vào sổ. Rời sổ khi đúng hoàn toàn ở 2 ngày lịch khác nhau (giờ VN). Thẻ đã tạo từ lượt thi sau đó bị hủy vẫn được giữ.
- `GET /web/student/review/notebook/{questionId:int}` — Student. T23: nội dung, đáp án đúng và lời giải theo ngân hàng hiện tại của câu đã có thẻ của chính học viên (câu ẩn/xóa → 404 `NOTEBOOK_ITEM_NOT_FOUND`), kèm trạng thái thẻ.
- `PUT /web/student/review/notebook/{questionId:int}` — Student. T23: body `{ reasonCode?, note? }` (lý do: `notLearned`, `misconception`, `misread`, `calculation`, `guess`; ghi chú ≤ 200 ký tự).
- `DELETE /web/student/review/notebook/{questionId:int}` — Student. T23: bỏ câu khỏi sổ; thẻ vẫn còn để ôn.
- `POST /web/student/review/notebook` — Student. T23: "Thêm vào sổ" từ trang xem lại. Body `{ sourceKind: exam|practice, sourceId, questionId }` (Guid câu trong snapshot). Lượt thi phải đã được xem lại (không hủy, được xem kết quả, lịch đã kết thúc, còn là thành viên lớp); phiên luyện tập phải đã chốt. Nguồn không hợp lệ → 404 `NOTEBOOK_SOURCE_NOT_FOUND`; câu đã ẩn/môn không còn được luyện → 409 `NOTEBOOK_QUESTION_UNAVAILABLE`.
- Quy tắc T23: đánh giá tự động sai → Again, đúng một phần → Hard, đúng → Good (chậm > 1,5 × trung vị của câu khi có ≥ 10 lượt có thời gian, hoặc CBM "không chắc" → Hard; CBM "rất chắc" và không chậm → Easy). FSRS-6 theo ngày, mức ghi nhớ 0,9, khoảng 1–180 ngày, hạn ôn ≤ ngày thi gần nhất − 1 ngày (trừ khi ngày thi còn &lt; 2 ngày). Rời sổ khi đúng hoàn toàn 2 lần liên tiếp cách nhau ≥ 1 ngày.

## Lớp, xếp hạng, phân tích, báo cáo (T10–T13)
- `GET /web/student/classes` — Student.
- `POST /web/student/classes/join` — Student.
- `DELETE /web/student/classes/{classId:int}` — Student.
- `GET /web/student/classes/{classId:int}/ranking` — Student. Chỉ thấy điểm và hạng của mình; hạng chỉ hiện khi lớp có ≥ 5 học viên có điểm.
- `GET /web/student/analysis` — Student. Phân tích theo chương/tag từ outcome của chính học viên; tham số `days` 1–365. T22: mỗi nhóm `stats` thêm `mastery` = { mean, low, high, effectiveN, level, uncertain } (% 0–100, Beta với prior Beta(1,1), giảm trọng số half-life `Mastery:HalfLifeDays` = 30 ngày, đúng một phần tính một phần); `level` cũ giữ nguyên (tỉ lệ thô).
- `GET /web/teacher/classes` — Teacher.
- `GET /web/teacher/classes/{classId:int}/members` — Teacher.
- `GET /web/teacher/classes/{classId:int}/students/lookup` — Teacher.
- `POST /web/teacher/classes/{classId:int}/members` — Teacher.
- `POST /web/teacher/classes/{classId:int}/members/{membershipId:int}/approve` — Teacher.
- `DELETE /web/teacher/classes/{classId:int}/members/{membershipId:int}` — Teacher.
- `GET /web/teacher/classes/{classId:int}/schedules` — Teacher.
- `GET /web/teacher/classes/{classId:int}/results` — Teacher.
- `GET /web/teacher/classes/{classId:int}/ranking` — Teacher.
  - Điểm quy về thang 10, đồng hạng kiểu 1-1-3, nhóm Top/Bottom 20%. Lịch không làm tính 0.
  - Giới hạn 500 học viên, 200 lịch: `CLASS_TOO_LARGE`.
- `GET /web/teacher/classes/{classId:int}/analysis` — Teacher. Báo cáo lớp:
  - Theo chương: học viên "Yếu".
  - Câu hay sai: tỉ lệ đúng < 40% với ≥ 10 lượt, kèm đáp án nhiễu hoặc câu trả lời sai phổ biến (loại 4). T21: thêm `averageScore` (%, tính cả đúng một phần) và `medianTimeMs`.
  - T22: `tags` = thành thạo của lớp theo tag (`mastery` như trên, `weakCount`, `weakStudents`) và `mastery` = cấu hình đã dùng. Tuổi dữ liệu ở báo cáo lớp tính so với lần làm bài mới nhất của lớp (không so với hôm nay). Mức `insufficient` xét theo số câu thật (< MinQuestions); `effectiveN` nhỏ chỉ gắn `uncertain`.
- `GET /web/teacher/classes/{classId:int}/item-analysis` — Teacher. T22: chất lượng câu hỏi của lớp (chỉ bài thi, lượt được tính như báo cáo lớp).
  - Tham số `scheduleId` (tùy chọn) phải thuộc `schedules` (lịch được tính), nếu không → 404 `SCHEDULE_NOT_COUNTED`; lớp quá lớn → 422 `CLASS_TOO_LARGE`.
  - Mỗi câu: `p` + `pLow`/`pHigh` (Wilson 95%), `discrimination` (point-biserial hiệu chỉnh), `indexD`, `keyUpperRate`/`keyLowerRate` (nhóm 27%), `distractors` (chỉ phương án SAI của câu loại 1–3, % chung / nhóm trên / nhóm dưới), `wrongTexts` (câu điền ngắn), `flags` (`tooHard`, `tooEasy`, `weakDiscrimination`, `suspectKey`, `ineffectiveDistractor`, `lowData`).
  - Ngưỡng `ItemAnalysis:*` (mặc định cờ độ khó ≥ 10 lượt, cờ phân biệt ≥ 30 lượt); cache 300 giây. Không trả đáp án đúng.
- `GET /web/questions/{id:int}/statistics` — QuestionManagement. T22: số liệu như trên của một câu trên mọi lượt thi đã chốt, chưa hủy (tối đa 2000 lượt gần nhất); `item` = null khi chưa có lượt nào; câu không tồn tại → 404.
- `GET /web/teacher/classes/{classId:int}/report.xlsx` — Teacher. File 7 sheet (T21: sheet câu hay sai thêm cột điểm trung bình câu và thời gian trung vị; T22: thêm "Theo tag" và "Chất lượng câu hỏi" ở cuối; T24: thêm "Hiểu sai thường gặp" ở cuối, phương án nhiễu ở sheet chất lượng kèm tên hiểu sai), ≤ 10 MB (`EXPORT_TOO_LARGE`); có audit `class.report.export`.

## Hiểu sai theo phương án (T24)
- `GET /web/misconceptions` — QuestionManagement. T24: danh mục hiểu sai của một môn. Tham số `subjectId` (bắt buộc), `chapterId?`, `textSearch?` (so không dấu), `includeHidden?`. Mỗi dòng: `id`, `subjectId`, `chapterId`, `chapterName`, `name`, `description`, `status` (1 hoạt động, 0 tạm ngừng, 255 đã ẩn), `optionCount` (số phương án đang gắn).
- `POST /web/misconceptions` — QuestionManagement. Body `{ subjectId, chapterId?, name (1–200), description? (≤ 1000), status? 0|1 }`. Chương phải thuộc môn và đang hoạt động. Tên trùng trong môn sau chuẩn hóa (bỏ dấu, chữ thường, gộp khoảng trắng; tính cả hiểu sai đã ẩn) → 409 kèm Id có sẵn. Audit `misconception.create`.
- `PUT /web/misconceptions/{id:int}` — QuestionManagement. Body như trên; không đổi được môn (400); `status` 0/1 để tạm ngừng/hiện lại (kể cả đã ẩn), bỏ trống thì giữ. Audit `misconception.update`.
- `DELETE /web/misconceptions/{id:int}` — QuestionManagement. Chưa được dùng → xóa hẳn (`data = "deleted"`); đang gắn với phương án hoặc là hiểu sai gần nhất của thẻ sổ lỗi → ẩn (`data = "hidden"`, Status 255). Audit `misconception.delete` / `misconception.hide`.
- `GET /web/questions/{questionId:int}/answer-misconceptions` — QuestionManagement. Phương án của câu kèm hiểu sai đang gắn: `options[] = { answerId, content, isCorrect, linkable, misconceptionId, misconceptionName, misconceptionStatus }`, `questionId`, `subjectId`, `questionTypeId`, `linkableType` (câu loại 1–3), `usedInExam`. Câu đã xóa → 404.
- `PUT /web/questions/{questionId:int}/answer-misconceptions` — QuestionManagement. Body `{ links: [{ answerId, misconceptionId | null }] }` — thay toàn bộ liên kết của câu (phương án không gửi = gỡ). Chỉ phương án SAI của câu loại 1–3, mỗi phương án tối đa một hiểu sai; hiểu sai phải cùng môn và đang hoạt động (giữ nguyên liên kết cũ tới hiểu sai đã tạm ngừng/ẩn thì được). Dùng được cả với câu đã có trong đề (không đổi điểm). Gỡ/đổi/thêm trong một transaction (lỗi thì không đổi gì); phương án vừa thay đổi hoặc lưu đồng thời → 409. Audit `question.misconceptions` khi có thay đổi.
- Sửa câu chưa dùng (đáp án bị xóa và tạo lại): liên kết được giữ cho phương án mới còn SAI có nội dung trùng khớp (so sau trim, phân biệt hoa thường), chỉ khi hiểu sai cùng môn mới và chưa ẩn; phương án đổi nội dung thì mất liên kết.
- Ghi chú: các thống kê hiểu sai (lớp, Excel, phân tích, sổ lỗi, luyện theo hiểu sai) bỏ qua liên kết nằm trên phương án hiện là đáp án đúng (phòng thủ; API sửa lẻ phương án đã khóa 405).
- `GET /web/teacher/classes/{classId:int}/misconceptions` — Teacher (quyền như báo cáo lớp). T24: "Hiểu sai thường gặp" trên cùng lượt được tính của báo cáo lớp (mỗi học viên một lượt mỗi lịch), `scheduleId?` như `item-analysis` (404 `SCHEDULE_NOT_COUNTED`, 422 `CLASS_TOO_LARGE`). Mỗi mục: `id`, `name`, `description`, `chapterName`, `hidden`, `studentCount` (học viên đã chọn ≥ 1 phương án gắn hiểu sai), `exposedStudents` (học viên có làm — kể cả bỏ trống — câu chứa phương án gắn hiểu sai), `rate` (%), `picks` (số câu trả lời có chọn), `options[] { questionId, questionContent, questionHidden, answerId, answerContent, picks }`, `students[] { userId, fullName, userName, picks }`. Trả về `{ classId, scheduleId, computedAtUtc, attemptCount, schedules[], items[] }`. Liên kết theo hiện tại, bỏ qua phương án hiện là đáp án đúng; không trả đáp án đúng.
- Phương án nhiễu ở `item-analysis` và `statistics` có thêm `misconceptionId`, `misconceptionName` (liên kết hiện tại, gắn sau cache nên sửa liên kết thấy ngay; hiểu sai ẩn/tạm ngừng có hậu tố).
- Học viên (T24, chỉ khi đã được xem đáp án): phương án SAI đã chọn có `misconception = { id, name, description }` (chỉ hiểu sai đang hoạt động) ở `GET /web/student/attempts/{id}/review` và `GET /web/student/practice/{id}/review`; kết quả "Kiểm tra câu này" và `checked` của phiên có `misconceptions[] = { optionId, id, name, description }`. Không có gì trong DTO làm bài.
- Sổ lỗi sai (T24): thẻ nhớ hiểu sai của phương án sai đã chọn ở lần sai gần nhất (`ReviewCards.LastMisconceptionId`). `notebook` có `misconceptionName`, `suggestedReasonCode` (`misconception` khi chưa chọn lý do); chi tiết có `card.lastMisconception` và `card.suggestedReasonCode`. Chỉ gợi ý, không tự đặt lý do.
- `GET /web/student/analysis` (T24): thêm `misconceptions[]` — tối đa 5 hiểu sai (đang hoạt động, của môn) gặp nhiều nhất trong cửa sổ `days`: `{ id, name, description, chapterName, count, questionCount }`.
- `POST /web/student/practice/misconception` — Student. T24: "Luyện các câu này". Body `{ subjectId, misconceptionId }`. Phiên luyện tập kiểm từng câu gồm tối đa 20 câu còn dùng được của môn có phương án gắn hiểu sai (chọn ngẫu nhiên; câu thuộc đoạn kéo cả đoạn). Môn không được luyện → 403; hiểu sai không tồn tại/ẩn/khác môn → 404 `MISCONCEPTION_NOT_FOUND`; không còn câu → 409 `PRACTICE_NOT_ENOUGH_QUESTIONS`; giới hạn 3 phiên mở như luyện tập.

## Nhật ký liêm chính và khóa phiên (T25)
Lịch thi có `securityLevel` (0 Thường, 1 Phòng máy; trong DTO tạo/sửa lịch, null khi sửa = giữ nguyên; đổi khi lịch đã có lượt → 409). Chỉ áp dụng cho bài thi (không áp cho luyện tập/thi thử).
Thay đổi ở luồng làm bài (không thêm route):
  - Bắt đầu lượt nhận body tùy chọn `{ noticeAcknowledged }` (ghi vào sự kiện `start`). Lượt mới trả `sessionKey` một lần (server chỉ lưu SHA-256); FE gửi lại ở header `X-Attempt-Session`. Phản hồi trạng thái lượt có thêm `securityLevel`.
  - Mức 1: bắt đầu/mở/lưu/nộp từ IP ngoài dải mạng của phòng → 403 `IP_NOT_ALLOWED` (+ sự kiện `ipBlocked`, tối đa 1/phút); khóa phiên sai/thiếu → 409 `ATTEMPT_SESSION_LOCKED` (+ `otherDevice`). Phòng chưa khai dải mạng = không chặn IP.
  - Mức 0: chỉ ghi nhận — gửi khóa khác → `otherDevice`; mở bài (bắt đầu lại/GET) trên thiết bị mới cấp khóa mới. FE hiện tại luôn gửi header (trình duyệt chưa có khóa gửi `none`, bị coi là thiết bị khác); client cũ không gửi header ở mức 0 không bị coi là thiết bị khác.
  - FE lưu khóa trong localStorage (theo trình duyệt): đóng tab rồi mở lại không bị khóa; các tab cùng trình duyệt dùng chung khóa. Khóa là bearer token — sao chép thủ công sang máy khác vẫn dùng được (giới hạn đã biết). Nếu phản hồi bắt đầu lượt bị mất (mạng), lần thử lại ở mức 1 bị 409 → giáo viên "cho làm tiếp trên thiết bị mới".
  - Sau khi giáo viên "cho làm tiếp trên thiết bị mới", lần mở bài kế tiếp (bắt đầu lại/GET) được cấp khóa mới.
  - Sự kiện server: `start`, `save` (gộp, tối đa 1/phút), `ipChanged` (chỉ khi cùng họ IPv4/IPv6, tối đa 1/phút; cờ cần ≥ `FlagIpChanges` lần, mặc định 2), `ipBlocked`, `otherDevice`, `rebound`, `submitted`/`timedOut`, `voided`, `voidRequested`. `visibility-hidden` ghi thêm sự kiện `hidden` cùng EventId.
  - Cờ "Cần xem" (`ExamAttempts.IntegrityFlags`, lý do theo thứ tự `tabSwitches`, `hiddenTime`, `otherDevice`, `ipOutside`, `ipChanged`, `paste`); ngưỡng ở appsettings `Integrity` (0 = tắt). Không tự hủy kết quả.
- `POST /web/attempts/{id:guid}/integrity-events` — Student, chủ lượt. Body `{ events: [{ eventId, kind, at?, length?, durationMs? }] }` (≤ 50, quá → 400 `TOO_MANY_EVENTS`). Loại nhận: `visible` (kèm `durationMs`), `blur`, `focus`, `fullscreenExit`, `copy`/`cut`/`paste` (chỉ `length`), `offline`, `online`; loại khác bị bỏ qua. Trùng `eventId` bỏ qua. Nhận khi đang làm hoặc ≤ 5 phút sau khi kết thúc (ngoài ra 409 `ATTEMPT_CLOSED`). Tối đa `MaxClientEvents` (500) sự kiện mỗi lượt, phần vượt chỉ đếm. Trả `{ accepted, duplicate, ignored, overflow }`. Giới hạn 30 lần/phút/học viên (`visibility-hidden`: 60) → 429 `TOO_MANY_REQUESTS`, kiểm trước khi lấy khóa ghi. Cờ chỉ tính lại khi nhận loại ảnh hưởng cờ (`visible`, `paste`, …).
- `GET /web/teacher/classes/{classId:int}/integrity` — Teacher, lớp của mình (admin mọi lớp). `scheduleId?` (phải thuộc lớp, ngược lại 404 `SCHEDULE_NOT_IN_CLASS`). Trả `{ classId, scheduleId, schedules[] { id, title, securityLevel, startTime, endTime, roomName }, items[] { attemptId, userId, userName, fullName, scheduleId, state, startedAt, finishedAt, needsReview, integrityFlags[], visibilityCount, clientEventCount, sessionBound, voidRequested }, thresholds }`; chỉ học viên đang thuộc lớp; lượt "cần xem" lên đầu; tối đa 1000.
- `GET /web/integrity/attempts/{id:guid}` — Teacher (lượt của học viên lớp mình, ở lịch gán cho lớp) / admin. Dòng thời gian: `attempt` (gồm `lastIp`, `sessionBound`, `securityLevel`), `summary { counts, tabSwitches, hiddenSeconds, pastes, otherDevices, ipChanges, ipBlocked, voidRequested, flags }`, `events[] { id, kind, source, clientAt, recordedAt, ip, detail, actorUserId, actorName }` (≤ 2000, `truncated`); `summary` tính trên toàn bộ nhật ký. Học viên không xem được.
- `POST /web/integrity/attempts/{id:guid}/rebind` — Teacher/admin. Body `{ reason? }` (≤ 500). "Cho làm tiếp trên thiết bị mới": gỡ khóa phiên của lượt đang làm (đã kết thúc → 409 `ATTEMPT_CLOSED`); sự kiện `rebound` + audit `integrity.rebind`.
- `POST /web/integrity/attempts/{id:guid}/void-request` — Teacher/admin. Body `{ reason }` (bắt buộc, ≤ 500 → 400 `REASON_REQUIRED`). Chỉ ghi nhận đề nghị hủy (sự kiện `voidRequested` + audit `integrity.voidRequest`); đã hủy → 409. Hủy kết quả vẫn chỉ admin.
- `GET /web/rooms/{id:int}/networks` — ScheduleManagement. `{ roomId, name, allowedNetworks, yourIp }`.
- `PUT /web/rooms/{id:int}/networks` — ScheduleManagement. Body `{ allowedNetworks }`: CIDR IPv4/IPv6 hoặc một địa chỉ, cách nhau dấu phẩy/khoảng trắng/xuống dòng, ≤ 20 (không nhận `/0`); chuẩn hóa về địa chỉ mạng, bỏ trùng; rỗng = không giới hạn. Body thêm `force?`: phòng đang có lượt Phòng máy làm dở mà dải mạng thay đổi → 409 `ROOM_IN_USE_BY_LAB_EXAM` kèm `data.inProgressAttempts`, gửi lại với `force: true` để lưu. Audit `room.networks`.
- Danh sách lượt thi admin (T25): thêm lọc `needsReview` và cột `needsReview`, `integrityFlags[]`, `visibilityCount`, `voidRequested`. Hủy lượt ghi thêm sự kiện `voided`. Excel báo cáo lớp: sheet xếp hạng thêm "Cần xem" (số lượt được tính bị gắn cờ) và "Số lần rời tab".
- Lưu trữ: IP đầy đủ lưu trong nhật ký; chưa có job xóa tự động (thông báo cho học viên không hứa thời hạn lưu).

## Gia hạn thời gian và mô tả ảnh (T26)
Hồ sơ gia hạn (`StudentAccommodations`): một mức cho mỗi học viên — 0/25/50/100 %, dùng cho mọi lịch thi và thi thử. Không lưu lý do/chẩn đoán; mỗi lần đổi ghi audit `accommodation.set`.
Thay đổi ở luồng làm bài (không thêm route):
  - Bắt đầu lượt chụp mức hiện tại vào `ExamAttempts.ExtraTimePercent`; phút cộng thêm = ceil(thời lượng × %). Hạn nộp = min(bắt đầu + thời lượng + phút cộng thêm, giờ đóng lịch + phút cộng thêm): được làm quá giờ đóng lịch tối đa đúng phần cộng thêm; giờ được bắt đầu không đổi. Đổi hồ sơ sau khi đã mở bài không ảnh hưởng lượt đó.
  - Trạng thái lượt có thêm `extraTimePercent`, `extraMinutesGranted`. `integrity-events` trả thêm `deadline`, `extraMinutesGranted` (FE cập nhật đồng hồ khi giáo viên cộng giờ).
  - "Lịch đã kết thúc" ở xem lại đáp án (`REVIEW_NOT_RELEASED`, `reviewAvailable` trong `attempts/mine`), sổ lỗi, phân tích học viên, thẻ ôn và xếp hạng lớp (`notEnded`) chờ tới khi không còn lượt đang làm có hạn nộp sau thời điểm hiện tại.
  - Lịch thi của học viên (`GET /web/student/schedules`) có thêm `durationMinutes`, `extraTimePercent`, `extraMinutes`; lượt đang làm còn hạn sau giờ đóng lịch giữ `scheduleState = open`.
  - Thi thử: thời lượng nhân theo hồ sơ lúc tạo phiên (`PracticeSessions.ExtraTimePercent`, trạng thái phiên có `extraTimePercent`).
- `GET /web/teacher/classes/{classId:int}/accommodations` — Teacher, lớp của mình (admin mọi lớp; lớp khác → 404). Trả `{ classId, levels[], items[] { userId, userName, fullName, extraTimePercent, updatedAt } }` của học viên đang thuộc lớp (tối đa 1000).
- `PUT /web/teacher/classes/{classId:int}/accommodations/{userId:guid}` — Teacher/admin. Body `{ extraTimePercent }`; ngoài 0/25/50/100 → 400 `INVALID_EXTRA_TIME`; học viên không đang thuộc lớp → 404 `STUDENT_NOT_IN_CLASS`. Trả `{ userId, extraTimePercent, changed }`.
- `POST /web/integrity/attempts/{id:guid}/extend` — Teacher (lượt của học viên lớp mình) / admin. Body `{ minutes (1–60), reason (bắt buộc, ≤ 500) }` → 400 `INVALID_EXTEND_MINUTES` / `REASON_REQUIRED`. Chỉ lượt đang làm, chưa hết giờ (ngược lại 409 `ATTEMPT_CLOSED`); tổng phút cộng mỗi lượt ≤ 120 → 409 `EXTEND_LIMIT_REACHED` kèm `data { grantedMinutes, maxMinutes }`. Hạn nộp mới có thể quá giờ đóng lịch. Sự kiện `timeExtended` (không ảnh hưởng cờ) + audit `attempt.extend`. Trả `{ attemptId, deadline, extraMinutesGranted }`. Danh sách liêm chính và dòng thời gian có thêm `extraTimePercent`, `extraMinutesGranted` (dòng thời gian: `maxExtraMinutes`).
- `PUT /web/questions/{questionId:int}/media/{mediaId:guid}` — QuestionManagement. Body `{ altText }`: sửa mô tả ảnh, được cả khi câu đã khóa (chỉ là mô tả; lượt đã mở giữ mô tả trong snapshot). Ảnh rỗng → 400 `MEDIA_ALT_REQUIRED`; > 250 ký tự → `MEDIA_ALT_TOO_LONG`. Audit `question.media.alt`.
- `PUT /web/question-groups/{id:int}/media/{mediaId:guid}` — QuestionManagement. Như trên cho media của đoạn dùng chung; audit `question.group.media.alt`.
  - Gắn media (`POST .../media` của câu hỏi và đoạn) nhận thêm `altText`; ảnh bắt buộc (`MEDIA_ALT_REQUIRED`), âm thanh không bắt buộc. Danh sách media trả `altText`, `missingAlt`; câu hỏi có `missingAltCount`, đoạn có `missingAltCount`. Snapshot/DTO làm bài, xem lại có `media[].alt`.

## AI soạn nháp lời giải từng phương án (T27)
AI tắt mặc định (`Ai:Enabled = false`); bật cần thêm khóa `ANTHROPIC_API_KEY` (biến môi trường hoặc user-secrets) — thiếu khóa thì coi như tắt. Provider `fake` (không gọi mạng) chỉ dùng ở Development cho test/UAT. Chỉ câu loại 1–3; chỉ gửi chữ (câu, phương án, đúng/sai, lời giải câu, tên hiểu sai, môn/chương) — không ảnh, không dữ liệu học viên. Nháp không đến học viên; duyệt mới ghi `Answers.Explanation`. Mỗi lần gọi ghi `AiArtifacts` (model, phiên bản prompt, mã băm đầu vào, token, chi phí). Audit `ai.generate`, `ai.approve`, `ai.reject`, `question.explanations` (không ghi nội dung).
Thay đổi ở luồng có sẵn (không thêm route):
  - Câu hỏi (`POST/PUT /web/questions`): mỗi phương án nhận/ trả thêm `explanation` (≤ 2000 ký tự; chỉ lưu cho loại 1–3).
  - Snapshot v9: phương án chụp `explanation` lúc bắt đầu. Xem lại bài thi, xem lại phiên luyện tập và kết quả chốt câu (`checked[]`/`result`: `optionExplanations[] { optionId, explanation }`) trả lời giải của phương án đúng và phương án sai đã chọn; sổ lỗi sai (`GET /web/review/notebook/{questionId}`) trả lời giải mọi phương án theo ngân hàng hiện tại.
- `GET /web/ai/status` — QuestionManagement. `{ enabled, model, dailyLimit, todayUsed, budgetExhausted, monthlyBudgetUsd, monthSpentUsd }` (hai trường cuối chỉ Admin, còn lại null).
- `POST /web/questions/{questionId:int}/ai/option-explanations` — QuestionManagement. Sinh nháp (hoặc trả nháp/bản đã duyệt cùng đầu vào — `cached = true`, không tính hạn mức). Trả `{ id, questionId, status, model, promptVersion, items[] { answerId, explanation }, costUsd, createdAtUtc, cached }`. Lỗi: 503 `AI_DISABLED`; 429 `AI_BUDGET_EXCEEDED` / `AI_DAILY_LIMIT` / `AI_RATE_LIMITED` (6 lần/phút); 400 `AI_UNSUPPORTED_TYPE` / `AI_TOO_FEW_OPTIONS`; 404 `QUESTION_NOT_FOUND`; 422 `AI_REFUSED`; 502 `AI_BAD_OUTPUT` / `AI_TRUNCATED` / `AI_UPSTREAM` / `AI_TIMEOUT`.
- `GET /web/questions/{questionId:int}/ai/option-explanations` — QuestionManagement. Nháp mới nhất chưa duyệt/bỏ, hoặc `null`.
- `POST /web/ai/artifacts/{id:guid}/approve` — QuestionManagement. Body `{ items[] { answerId, explanation } }` (nội dung đã sửa; rỗng = xóa lời giải phương án đó). Ghi vào phương án, nháp → `approved`. 409 `AI_ARTIFACT_NOT_DRAFT` / `AI_ARTIFACT_STALE` (phương án đã đổi do sửa câu) / `EXPLANATIONS_STALE`; 400 `EXPLANATIONS_REQUIRED` / `EXPLANATIONS_INVALID` / `EXPLANATION_TOO_LONG`. Trả lời giải hiện tại của các phương án.
- `POST /web/ai/artifacts/{id:guid}/reject` — QuestionManagement. Nháp → `rejected` (409 `AI_ARTIFACT_NOT_DRAFT`).
- `GET /web/questions/{questionId:int}/explanations` — QuestionManagement. `[{ answerId, content, isCorrect, explanation }]` của phương án đang hoạt động.
- `PUT /web/questions/{questionId:int}/explanations` — QuestionManagement. Body `{ items[] { answerId, explanation } }` — sửa tay, được cả khi câu đã dùng trong đề (không đổi điểm; bài đã làm giữ snapshot). Lỗi như duyệt.
- `GET /web/ai/usage` — Admin. Chi phí tháng hiện tại: `{ month, enabled, model, budgetUsd, spentUsd, calls, drafts, approved, rejected, byModel[], tutorModel, tutorCalls, tutorCostUsd }` (drafts/approved/rejected chỉ tính lời giải phương án; T28 thêm ba trường gia sư).

## Gia sư AI "Vì sao em sai?" (T28)
Dùng chung cổng AI của T27 (tắt mặc định; provider `fake` cho test/UAT), cấu hình riêng `Ai:Tutor` (mặc định `claude-sonnet-5-5`, effort `low`, `PerStudentDailyLimit = 20` lượt sinh mới/học viên/ngày, trúng cache không tính) và chung ngân sách tháng `Ai:MonthlyBudgetUsd`. Ngữ cảnh truy hồi có cấu trúc (không vector): nội dung câu, phương án + đúng/sai, phương án học viên đã chọn, lời giải câu, lời giải phương án (snapshot v9 / ngân hàng), hiểu sai đã gắn (tên + mô tả), chữ đoạn đọc chung, tên môn/chương — không gửi định danh học viên. Chỉ câu loại 1–3, chỉ câu SAI, chỉ ở chỗ học viên đã được xem đáp án. Khóa theo trạng thái: học viên có lượt thi đang làm → 403 `AI_TUTOR_LOCKED_EXAM`. Mỗi lần sinh ghi `AiArtifacts` (`kind = tutorHint`, `selectionKey`), cache dùng chung giữa học viên theo mã băm (câu + lựa chọn + model + phiên bản prompt). Trạng thái: `draft` (chưa kiểm duyệt — vẫn hiện, có nhãn), `approved`, `flagged` (học viên báo sai — ẩn chờ giảng viên), `hidden`; hai trạng thái sau không đến học viên và không sinh lại. Lần gọi đã bị tính tiền nhưng không dùng được (từ chối / bị cắt / sai khuôn) vẫn ghi một dòng `hidden` với `contentJson = {"error": mã}` và chi phí thật: tính vào ngân sách tháng và hạn mức ngày, làm cache âm (cùng đầu vào trả lại `fallback` với mã đó, không gọi lại), không hiện cho giảng viên. Hạn mức ngày tính theo ngày giờ Việt Nam (UTC+7).
Nguồn (`source`) và ngữ cảnh: `practice` (phiên perQuestion đang làm, câu đã chốt; `contextId` = phiên, `itemId` = Id câu trong snapshot), `practiceReview` (phiên đã nộp), `examReview` (lượt thi — cùng điều kiện với `GET /web/attempts/{id}/review`), `notebook` (`questionId` = câu ngân hàng trong sổ lỗi sai; lựa chọn lấy từ lần sai gần nhất, không tìm được → coi như không chọn).
- `GET /web/ai/tutor/status` — đăng nhập. `{ enabled, locked }` (`locked` = đang có lượt thi mở).
- `POST /web/ai/tutor` — đăng nhập, chủ ngữ cảnh. Body `{ source, contextId?, itemId?, questionId? }`. Trả `{ fallback, reason, artifactId, reviewed, content { hint, misconception, explanation, selfCheck }, cached }`. `fallback = true` (200) khi không có nội dung AI: `reason` = `AI_TUTOR_HIDDEN` / `AI_RATE_LIMITED` (10 lần gọi thật/phút) / `AI_BUDGET_EXCEEDED` / `AI_DAILY_LIMIT` / mã lỗi gateway — FE hiện lời giải tĩnh. Lỗi: 503 `AI_DISABLED`; 403 `AI_TUTOR_LOCKED_EXAM` / `AI_TUTOR_NOT_REVEALED`; 400 `AI_TUTOR_INVALID_SOURCE` / `AI_TUTOR_NOT_WRONG` / `AI_UNSUPPORTED_TYPE`; 404 `AI_TUTOR_CONTEXT_NOT_FOUND` / `AI_TUTOR_QUESTION_NOT_FOUND`.
- `POST /web/ai/tutor/events` — đăng nhập, chủ ngữ cảnh. Body `{ source, contextId?, action, artifactId?, items[] { itemId?, questionId? } }`; `action` ∈ `shown` (lô ≤ 100 câu, câu không hợp lệ bị bỏ qua), `opened` / `level2` / `level3` / `helpful` / `notHelpful` / `report` (đúng 1 câu + `artifactId` của câu đó). Mỗi (học viên, nguồn, ngữ cảnh, câu, hành động, bản) ghi một lần; `helpful`/`notHelpful` loại trừ nhau; `report` chuyển bản `draft` → `flagged` (bản đã duyệt không bị báo sai; FE ẩn nút); `artifactId` phải đúng câu và đúng lựa chọn của học viên ở ngữ cảnh đó. Trả `{ recorded }`. 403 `AI_TUTOR_LOCKED_EXAM` khi đang có lượt thi mở. 429 `AI_RATE_LIMITED` (60 lần/phút); 400 `AI_TUTOR_INVALID_EVENT`; 404 `AI_ARTIFACT_NOT_FOUND`.
- `GET /web/questions/{questionId:int}/ai/tutor-hints` — QuestionManagement. ≤ 100 bản mới nhất: `[{ id, status, selectionKey, selected[] (nội dung phương án đã chọn), content (bản đang hiện), original (bản AI), edited, model, costUsd (chỉ Admin; giảng viên nhận null), createdAtUtc, reviewedAtUtc, opened, helpful, notHelpful, reports }]`.
- `POST /web/ai/tutor-hints/{id:guid}/approve` — QuestionManagement. Body tùy chọn `{ hint, misconception, explanation, selfCheck }` (bản sửa; nấc 1 và 3 bắt buộc, giới hạn 500/800/2500/500 ký tự → 400 `TUTOR_HINT_INVALID`). Trạng thái bất kỳ → `approved` (bỏ nhãn). Audit `ai.tutor.approve`.
- `POST /web/ai/tutor-hints/{id:guid}/hide` — QuestionManagement. → `hidden`. Audit `ai.tutor.hide`.
- `GET /web/ai/tutor/usage` — QuestionManagement. Query `subjectId` tùy chọn. 30 ngày gần nhất: `{ days, enabled, model, total { shown, opened, openRate, level2, level3, helpful, notHelpful, reports }, generated (gồm cả lần gọi hỏng), failed (lần gọi hỏng đã tính tiền), flaggedWaiting, costUsd (chỉ Admin), bySubject[] { subjectId, subjectName, usage } }` — không có số liệu từng học viên.
Cấu hình kiểm thử (T28, Q28-11): `RateLimit:AuthPublicPermitLimit` (mặc định 5 lần/phút/IP cho đăng nhập/đăng ký) — API test đặt cao để UAT chạy không cần nghỉ.

## Ma trận đề và copilot soạn đề (T29)
Ma trận chương × mức độ cho một bài thi (bảng `ExamBlueprints`, một bài thi một ma trận): mỗi ô `{ chapterId (null = chương bất kỳ), questionLevelId, count }`; tổng các ô = số câu của bài thi; điểm chia đều như mã đề tay. Bộ chọn câu là hàm thuần (`BlueprintRules`), tái lập theo `seed`: ghép đúng số câu từng ô (câu lẻ hoặc cả đoạn dùng chung mà mọi câu con khớp ô), ưu tiên câu chưa lộ, rồi hoán đổi cục bộ để p trung bình mỗi mã đề gần p mục tiêu, giảm trùng câu giữa các mã đề và giảm câu đã lộ. p của câu = độ khó thực nghiệm khi có ≥ `ItemAnalysis:MinAnswers` lượt thi (tối đa 3000 lượt thi gần nhất của môn), không thì p trung bình của các câu có dữ liệu cùng mức độ (chưa có → 0,5). Câu đã lộ = nằm trong lượt thi (bài thi; không tính luyện tập/thi thử) nộp trong `exposureDays` ngày gần nhất. Cảnh báo: `P_SPREAD` (chênh p giữa các mã đề > 0,03), `EXPOSED_USED` (phải dùng câu đã lộ vì ô thiếu; không báo khi `allowExposed = true` — bộ chọn vẫn luôn ưu tiên câu chưa lộ, câu lộ lâu nhất trước), `OVERLAP_LIMIT` (vượt `maxOverlapPercent`). Lỗi trả thông điệp có tiền tố mã: `EXAM_NOT_FOUND` (404), `BLUEPRINT_NOT_FOUND` (404), `BLUEPRINT_LOCKED` (409, bài thi đã công khai), `BLUEPRINT_EMPTY` / `BLUEPRINT_INVALID` / `BLUEPRINT_TOTAL` / `BLUEPRINT_MISMATCH` (400).
- `GET /web/exams/{examId:int}/blueprint` — ExamManagement. `{ examId, subjectId, numberOfQuestions, examStatus, exists, cells[], targetP, exposureDays, allowExposed, variantCount, maxOverlapPercent, updatedAtUtc }` (chưa có ma trận → `exists = false`, giá trị mặc định).
- `PUT /web/exams/{examId:int}/blueprint` — ExamManagement. Body `{ cells[], targetP? (0–1, null = p trung bình ngân hàng theo ma trận), exposureDays? (0–3650, mặc định 365), allowExposed?, variantCount? (1–10), maxOverlapPercent? (0–100) }`. Chương phải thuộc môn và chưa ẩn; mức độ đang dùng. Audit `exam.blueprint`.
- `GET /web/exams/{examId:int}/blueprint/cells` — ExamManagement. Query `exposureDays` tùy chọn. Lưới khả dụng: `{ chapters[] {id,name}, levels[] {id,name}, cells[] { chapterId, questionLevelId, available, exposed, withData, meanP }, exposureDays, minAnswers }` (ô `chapterId = null` = mọi chương).
- `POST /web/exams/{examId:int}/blueprint/preview` — ExamManagement. Body `{ seed? }`. Không ghi gì. Dùng ma trận đã lưu. `{ seed, targetP, pSpread, maxPSpread, warnings[], variants[] { index, suggestedCode, questionIds[], cells[][] (câu theo từng ô), meanP, dataShare, exposedIds[] }, shortages[] { chapterId, chapterName, questionLevelId, levelName, available, needed }, overlaps[] { a, b, shared, percent }, blueprintCells[], candidates[] { id, content, chapterId, levelId, groupId, groupOrder, p, hasData, exposed, lastExposedUtc, aiOrigin }, candidatesTruncated }`. Có ô thiếu → `variants = []`, `shortages` khác rỗng (FE gợi ý "AI soạn nháp" cho ô đó).
- `POST /web/exams/{examId:int}/blueprint/variants` — ExamManagement. Body `{ variants[] { code, questionIds[] } }` (1–10, mã không trùng). Mỗi mã đề phải khớp ma trận đã lưu rồi được tạo qua đúng đường `POST /web/exams/{id}/variants` (mọi kiểm tra cũ: số câu, câu đang hoạt động cùng môn, đoạn nguyên khối, mã không trùng, bài chưa công khai) — tất cả trong một transaction; mã đề ở trạng thái 2 (nháp). Trả danh sách mã đề như `GET /web/exams/{id}/variants`. Audit `exam.blueprint.variants`.

AI soạn nháp câu (Q29-9/10 a): chỉ loại 1–3, tối đa 5 câu một lần cho một ô; gửi tên môn/chương/mức độ, ghi chú của giảng viên (≤ 2000 ký tự), tối đa 3 câu mẫu đang hoạt động của ô và ≤ 30 hiểu sai đang dùng của môn/chương — không gửi dữ liệu học viên. Cùng model/effort/ngân sách tháng với T27, `Ai:QuestionDraftMaxOutputTokens` (mặc định 12000); mỗi lần gọi tính 1 lượt trong `Ai:PerUserDailyLimit` (chung với lời giải phương án). Câu trùng gần nguyên văn với câu chưa xóa của môn (hoặc trùng nhau) bị bỏ. Câu tạo ra lưu `Status = 0` (không vào đề/luyện tập) + mỗi câu một dòng `AiArtifacts` (`kind = questionDraft`, `subjectId`, `batchId`, nội dung AI gốc + ghi chú; dòng đầu của lần gọi mang toàn bộ token/chi phí). Lần gọi không tạo được câu nào (lỗi đã tính tiền, hoặc toàn câu trùng) ghi một dòng không gắn câu (`questionId = null`, `contentJson = {"error": mã}`); `AI_REFUSED` / `AI_TRUNCATED` / `AI_BAD_OUTPUT` với cùng đầu vào không gọi lại (cache âm). Câu AI chờ duyệt không được kích hoạt qua `PUT /web/questions/{id}` (400 `AI_DRAFT_NOT_APPROVED`), câu AI đã bị bỏ không được hiện lại (400 `AI_DRAFT_DISCARDED`), câu AI chờ duyệt không được đổi môn (400 `AI_DRAFT_SUBJECT_LOCKED`); `GET /web/questions` trả thêm `aiOrigin` (`aiDraft` / `ai` / null).
- `POST /web/subjects/{subjectId:int}/ai/question-drafts` — QuestionManagement. Body `{ chapterId?, questionLevelId, questionTypeId (1–3), count (1–5), note? }`. Trả `{ batchId, model, created[] { questionId, artifactId, content }, droppedDuplicates, droppedInvalid, costUsd (chỉ Admin) }`. Lỗi như T27: 503 `AI_DISABLED`; 429 `AI_RATE_LIMITED` (6 lần gọi thật/phút) / `AI_BUDGET_EXCEEDED` / `AI_DAILY_LIMIT`; 422 `AI_REFUSED`; 502 `AI_BAD_OUTPUT` / `AI_TRUNCATED` / `AI_UPSTREAM` / `AI_TIMEOUT`; 400 `AI_UNSUPPORTED_TYPE` / `AI_DRAFT_INVALID` / `AI_DRAFT_NOTE_TOO_LONG` / `CHAPTER_INVALID` / `LEVEL_INVALID`; 404 `SUBJECT_NOT_FOUND`. Audit `ai.question-draft` (không ghi nội dung câu).
- `GET /web/subjects/{subjectId:int}/ai/question-drafts` — QuestionManagement. ≤ 200 câu AI chờ duyệt (câu còn `Status = 0`): `[{ questionId, artifactId, content, questionTypeId, chapterId, chapterName, questionLevelId, levelName, note, suggestedMisconceptions, createdAtUtc, model }]`.
- `POST /web/questions/{questionId:int}/ai-draft/approve` — QuestionManagement. Câu → `Status = 1`, nháp → `approved`; gắn hiểu sai gợi ý vào phương án SAI còn trùng nội dung (không phân biệt hoa thường), hiểu sai còn hoạt động cùng môn, phương án chưa có liên kết. Trả `{ questionId, linkedMisconceptions }`. 404 `AI_DRAFT_NOT_FOUND`; 409 `AI_DRAFT_NOT_PENDING`. Audit `ai.question-draft.approve`.
- `POST /web/questions/{questionId:int}/ai-draft/discard` — QuestionManagement. Câu → 255 (xóa mềm), nháp → `rejected` (chi phí giữ lại). Lỗi như duyệt. Audit `ai.question-draft.discard`.
- `GET /web/subjects/{subjectId:int}/ai/question-audit` — QuestionManagement. Hậu kiểm (Q29-11 a) từ số liệu bài thi của môn: `{ subjectId, aiApproved, aiPending, aiWithData, aiFlagged, aiFlagRate, humanWithData, humanFlagged, humanFlagRate, minDiscrimination, reviewFlags[], items[] { questionId, content, answers, p, discrimination, flags[] } }` — chỉ tính câu đủ dữ liệu (≥ `ItemAnalysis:MinDiscrimination` lượt); bị gắn cờ = `weakDiscrimination` / `suspectKey` / `tooEasy`. Phân tích chất lượng câu hỏi (T22) trả thêm `aiOrigin` mỗi câu và cờ `aiReview` cho câu AI bị gắn cờ.
- `GET /web/ai/usage` (T27) trả thêm `questionDrafts { calls, created, approved, discarded, pending, costUsd }`.
