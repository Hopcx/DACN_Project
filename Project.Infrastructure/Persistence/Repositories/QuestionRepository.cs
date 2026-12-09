using Microsoft.EntityFrameworkCore;
using Project.Domain.Entities;
using Project.Domain.Interfaces.ADO;
using Project.Domain.Interfaces.Repositories;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Data;

namespace Project.Infrastructure.Persistence.Repositories
{
    public class QuestionRepository : IQuestionRepository
    {
        private readonly ProjectDACNDbContext _context;
        private readonly IADO _aDO;

        public QuestionRepository(ProjectDACNDbContext context, IADO aDO)
        {
            _context = context;
            _aDO = aDO;
        }

        public async Task<List<Question>> GetAllQuestionsAsync(string? textSearch, int? subjectId, int? questionTypeId, int? questionLevelId,
            int? chapterId = null, IReadOnlyCollection<int>? tagIds = null) =>
            await WithUsage(await Filtered(textSearch, subjectId, questionTypeId, questionLevelId, chapterId, tagIds).OrderBy(x => x.Id).ToListAsync());

        // T19 (nợ L7): một trang theo cùng bộ lọc và thứ tự Id; totalCount đếm trên bộ lọc, không tải nội dung
        public async Task<(List<Question> Items, int TotalCount)> GetQuestionsPageAsync(string? textSearch, int? subjectId, int? questionTypeId,
            int? questionLevelId, int? chapterId, IReadOnlyCollection<int>? tagIds, int page, int pageSize)
        {
            var query = Filtered(textSearch, subjectId, questionTypeId, questionLevelId, chapterId, tagIds);
            var total = await query.CountAsync();
            var items = await query.OrderBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            return (await WithUsage(items), total);
        }

        private IQueryable<Question> Filtered(string? textSearch, int? subjectId, int? questionTypeId, int? questionLevelId,
            int? chapterId, IReadOnlyCollection<int>? tagIds)
        {
            var query = _context.Questions.Include(x => x.Answers).Include(x => x.QuestionTags).Include(x => x.QuestionMedia).ThenInclude(x => x.Media).Include(x => x.Group).AsSplitQuery().AsNoTracking().AsQueryable();
            if (chapterId.HasValue) query = query.Where(x => x.ChapterId == chapterId.Value);
            if (tagIds is { Count: > 0 })
            {
                var wanted = tagIds.Distinct().ToList();
                query = query.Where(x => x.QuestionTags.Any(t => wanted.Contains(t.TagId)));
            }

            if (!string.IsNullOrWhiteSpace(textSearch))
            {
                query = query.Where(x => x.Content.Contains(textSearch.Trim()));
            }
            if (subjectId.HasValue) query = query.Where(x => x.SubjectId == subjectId.Value);
            if (questionTypeId.HasValue) query = query.Where(x => x.QuestionTypeId == questionTypeId.Value);
            if (questionLevelId.HasValue) query = query.Where(x => x.QuestionLevelId == questionLevelId.Value);
            return query;
        }

        private async Task<List<Question>> WithUsage(List<Question> questions)
        {
            var ids = questions.Select(x => x.Id).ToList();
            var used = await _context.ExamDetailQuestions.Where(x => ids.Contains(x.QuestionId))
                .Select(x => x.QuestionId).Distinct().ToListAsync();
            foreach (var question in questions) question.IsUsedInExam = used.Contains(question.Id);
            var origins = await AiOriginsAsync(ids);
            foreach (var question in questions) question.AiOrigin = origins.GetValueOrDefault(question.Id);
            return questions;
        }

        /// <summary>To-be T29: nguồn AI theo nháp câu mới nhất chưa bị bỏ (draft → "aiDraft", approved → "ai").</summary>
        private async Task<Dictionary<int, string>> AiOriginsAsync(List<int> ids)
        {
            if (ids.Count == 0) return new();
            var rows = await _context.AiArtifacts.AsNoTracking()
                .Where(a => a.Kind == AiArtifact.KindQuestionDraft && a.QuestionId != null && ids.Contains(a.QuestionId.Value) &&
                    (a.Status == AiArtifact.StatusDraft || a.Status == AiArtifact.StatusApproved))
                .Select(a => new { QuestionId = a.QuestionId!.Value, a.Status, a.CreatedAtUtc }).ToListAsync();
            return rows.GroupBy(x => x.QuestionId).ToDictionary(g => g.Key,
                g => g.Any(x => x.Status == AiArtifact.StatusApproved) ? "ai" : "aiDraft");
        }

        public async Task<Question> GetQuestionByIdAsync(int id)
        {
            var question = await _context.Questions.Include(x => x.Answers).Include(x => x.QuestionTags).Include(x => x.QuestionMedia).ThenInclude(x => x.Media).Include(x => x.Group).AsSplitQuery()
                .AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (question != null)
            {
                question.IsUsedInExam = await _context.ExamDetailQuestions.AnyAsync(x => x.QuestionId == id);
                question.AiOrigin = (await AiOriginsAsync([id])).GetValueOrDefault(id);
            }
            return question;
        }

        public async Task<List<Question>> GetQuestionsBySubjectIdAsync(int subjectId)
        {
            return await _context.Questions.Where(x => x.SubjectId == subjectId).ToListAsync();
        }

        public async Task<Question> CreateQuestionAsync(Question question)
        {
            try
            {
                var created = _context.Questions.Add(question).Entity;
                await _context.SaveChangesAsync();
                return created;
            }
            catch
            {
                return null;
            }
        }

        public async Task<Question> UpdateQuestionAsync(int id, Question question)
        {
            var existing = await _context.Questions.FindAsync(id);
            if (existing == null)
                return null;

            existing.Content = question.Content;
            existing.Status = question.Status;
            existing.SubjectId = question.SubjectId;
            existing.DocumentPath = question.DocumentPath;
            existing.QuestionTypeId = question.QuestionTypeId;
            existing.QuestionLevelId = question.QuestionLevelId;
            existing.UpdatedBy = question.UpdatedBy;
            existing.UpdatedAt = question.UpdatedAt;
            await _context.SaveChangesAsync();
            return existing;
        }

        public async Task<Question> DeleteQuestionAsync(int id)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var existing = await _context.Questions.FindAsync(id);
            if (existing == null)
                return null;
            // To-be T18: câu thuộc đoạn dùng chung phải gỡ khỏi đoạn trước khi xóa
            if (existing.GroupId != null) return null;
            if (await _context.ExamDetailQuestions.AnyAsync(x => x.QuestionId == id) ||
                await _context.AnswerSubmissions.AnyAsync(x => x.QuestionId == id))
                return null;

            existing.Status = 255;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return existing;
        }

        public async Task<Question?> SaveWithAnswersAsync(int? id, Question incoming, IReadOnlyList<Answer> answers,
            IReadOnlyCollection<int>? tagIds = null)
        {
            var newTags = (tagIds ?? Array.Empty<int>()).Distinct().ToList();
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            // T19 (nợ L1): kiểm lại chương/tag trong cùng transaction Serializable — khóa S/phạm vi giữ chương/tag
            // đã đọc tới khi commit, nên ẩn chương/tắt tag (không mở transaction) phải chờ lần lưu xong; không lọt câu "mồ côi"
            var problem = await MetadataProblemAsync(incoming.SubjectId, incoming.ChapterId, newTags, id);
            if (problem != null) throw new QuestionMetadataException(problem);
            Question question;
            byte? previousStatus = null;
            List<MisconceptionCarryOld> carryOld = new();   // To-be T24
            if (id.HasValue)
            {
                question = await _context.Questions.Include(x => x.Answers)
                    .FirstOrDefaultAsync(x => x.Id == id.Value);
                if (question == null || await _context.ExamDetailQuestions.AnyAsync(x => x.QuestionId == id.Value) ||
                    await _context.AnswerSubmissions.AnyAsync(x => x.QuestionId == id.Value) ||
                    await _context.QuestionAnswers.AnyAsync(x => x.QuestionId == id.Value))
                    return null;
                previousStatus = question.Status;   // T19 (nợ L2): để controller phân loại audit, không đọc thêm lần nữa
                // To-be T29 (Q29-10 a): câu AI chỉ được kích hoạt qua nút Duyệt (gắn hiểu sai gợi ý, ghi nguồn gốc).
                // Review R1: câu AI đã bị "Bỏ" (artifact rejected, chưa từng duyệt) cũng không được bật lại qua form/nút "Hiện".
                var draftStates = await _context.AiArtifacts.AsNoTracking()
                    .Where(a => a.QuestionId == id.Value && a.Kind == AiArtifact.KindQuestionDraft).Select(a => a.Status).ToListAsync();
                var aiApproved = draftStates.Contains(AiArtifact.StatusApproved);
                if (incoming.Status == 1 && question.Status != 1 && draftStates.Count > 0 && !aiApproved)
                    throw new QuestionMetadataException(draftStates.Contains(AiArtifact.StatusDraft)
                        ? "AI_DRAFT_NOT_APPROVED: câu do AI soạn chưa được duyệt — lưu ở trạng thái ngừng rồi bấm \"Duyệt\"."
                        : "AI_DRAFT_DISCARDED: câu do AI soạn đã bị bỏ, không thể dùng lại — hãy tạo câu mới.");
                // Review N4: câu AI còn chờ duyệt không được đổi môn (danh sách chờ duyệt/hậu kiểm theo môn của lần soạn)
                if (draftStates.Contains(AiArtifact.StatusDraft) && !aiApproved && incoming.SubjectId != question.SubjectId)
                    throw new QuestionMetadataException("AI_DRAFT_SUBJECT_LOCKED: câu AI đang chờ duyệt không được đổi môn — duyệt hoặc bỏ trước.");
                question.Content = incoming.Content;
                question.Status = incoming.Status;
                question.SubjectId = incoming.SubjectId;
                question.QuestionTypeId = incoming.QuestionTypeId;
                question.QuestionLevelId = incoming.QuestionLevelId;
                question.DocumentPath = incoming.DocumentPath;
                question.ChapterId = incoming.ChapterId;
                question.Explanation = incoming.Explanation;
                question.ShortAnswerIgnoreDiacritics = incoming.ShortAnswerIgnoreDiacritics;   // To-be T16
                question.ShortAnswerNumeric = incoming.ShortAnswerNumeric;
                question.ShortAnswerTolerance = incoming.ShortAnswerTolerance;
                // To-be T24 (Q24-3 a): nhớ liên kết hiểu sai của phương án cũ (cùng môn, chưa ẩn) để gắn lại theo nội dung trùng khớp
                var oldAnswerIds = question.Answers.Select(x => x.Id).ToList();
                var oldLinks = await _context.AnswerMisconceptions.AsNoTracking()
                    .Where(x => oldAnswerIds.Contains(x.AnswerId) && x.Misconception.SubjectId == incoming.SubjectId && x.Misconception.Status != 255)
                    .ToDictionaryAsync(x => x.AnswerId, x => x.MisconceptionId);
                carryOld = question.Answers.OrderBy(x => x.Id).Where(x => oldLinks.ContainsKey(x.Id))
                    .Select(x => new MisconceptionCarryOld(x.Content, x.IsCorrect, oldLinks[x.Id])).ToList();
                // Physical removal is safe only for questions never placed in an exam (liên kết hiểu sai xóa theo cascade).
                _context.Answers.RemoveRange(question.Answers);
                // To-be T2: tập tag thay thế toàn bộ
                _context.QuestionTags.RemoveRange(await _context.QuestionTags.Where(x => x.QuestionId == id.Value).ToListAsync());   // tổng kiểm (nợ T2 N-4): không I/O đồng bộ
                await _context.SaveChangesAsync();
            }
            else
            {
                question = incoming;
                _context.Questions.Add(question);
                await _context.SaveChangesAsync();
            }
            foreach (var answer in answers)
            {
                answer.QuestionId = question.Id;
                _context.Answers.Add(answer);
            }
            foreach (var tagId in newTags)
                _context.QuestionTags.Add(new QuestionTag { QuestionId = question.Id, TagId = tagId });
            if (carryOld.Count > 0)
            {
                var carried = MisconceptionCarry.Carry(carryOld, answers.Select(x => (x.Content, x.IsCorrect)).ToList(), question.QuestionTypeId);
                for (var i = 0; i < answers.Count; i++)
                    if (carried[i] is { } misconceptionId)
                        _context.AnswerMisconceptions.Add(new AnswerMisconception
                            { Answer = answers[i], MisconceptionId = misconceptionId, CreatedBy = answers[i].CreatedBy, CreatedAt = DateTime.UtcNow });
            }
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            var saved = await GetQuestionByIdAsync(question.Id);
            if (saved != null) saved.PreviousStatus = previousStatus;
            return saved;
        }

        public async Task<bool> ReferencesExistAsync(int subjectId, int questionTypeId, int? questionLevelId) =>
            await _context.Subjects.AnyAsync(x => x.Id == subjectId && x.Status == 1) &&
            await _context.QuestionTypes.AnyAsync(x => x.Id == questionTypeId && x.Status == true) &&
            (!questionLevelId.HasValue || await _context.QuestionLevels.AnyAsync(x => x.Id == questionLevelId.Value && x.Status == true));

        public async Task<string?> MetadataProblemAsync(int subjectId, int? chapterId, IReadOnlyCollection<int> tagIds, int? questionId = null)
        {
            // To-be T18: câu con của đoạn dùng chung không đổi môn được (đoạn chỉ chứa câu cùng môn)
            if (questionId.HasValue && await _context.Questions.AnyAsync(x => x.Id == questionId.Value && x.GroupId != null && x.SubjectId != subjectId))
                return "Câu thuộc đoạn dùng chung; gỡ khỏi đoạn trước khi đổi môn.";
            if (chapterId.HasValue)
            {
                var chapter = await _context.Chapters.AsNoTracking().Where(x => x.Id == chapterId.Value)
                    .Select(x => new { x.SubjectId, x.Status }).FirstOrDefaultAsync();
                if (chapter == null || chapter.Status == 255) return "Chương không tồn tại hoặc đã bị ẩn.";
                if (chapter.SubjectId != subjectId) return "Chương không thuộc môn của câu hỏi.";
            }
            if (tagIds.Count > 0)
            {
                var wanted = tagIds.Distinct().ToList();
                // Tag ẩn/tắt chỉ chặn gắn MỚI: tag đã liên kết sẵn với câu đang sửa được giữ lại
                var active = await _context.Tags.AsNoTracking().CountAsync(x => wanted.Contains(x.Id) &&
                    (x.Status == 1 || (questionId.HasValue && x.QuestionTags.Any(qt => qt.QuestionId == questionId.Value))));
                if (active != wanted.Count) return "Tag không tồn tại hoặc đã bị ẩn.";
            }
            return null;
        }

        public Task<List<Subject>> GetAvailableSubjectsAsync() =>
            _context.Subjects.AsNoTracking().Where(x => x.Status == 1).OrderBy(x => x.Name).ToListAsync();
    }
}
