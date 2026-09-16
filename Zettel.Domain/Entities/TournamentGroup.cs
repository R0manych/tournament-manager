namespace Zettel.Domain.Entities;

/// <summary>
/// Состав группы внутри группового этапа турнира.
/// </summary>
public class TournamentGroup
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public string PhaseId { get; set; } = null!;
    public string Label { get; set; } = null!;
    public int OrderIndex { get; set; }
    public List<Guid> ParticipantIds { get; set; } = new();
    public DateTime UpdatedAt { get; set; }

    public Tournament Tournament { get; set; } = null!;
}
