namespace Project.Domain.Entities;

/// <summary>
/// To-be T23 (Q23-2 a): nguồn (lượt thi / phiên luyện tập) đã được áp vào thẻ ôn của học viên — chống áp hai lần.
/// </summary>
public class ReviewCardSource
{
    public Guid UserId { get; set; }
    public string SourceKind { get; set; } = null!;
    public Guid SourceId { get; set; }
    public DateTime AppliedAtUtc { get; set; }
}
