namespace Zettel.Domain.Entities;

/// <summary>
/// Площадка, на которой физически идут бои.
/// </summary>
public class Piste
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public string Name { get; set; } = null!;
    public int OrderIndex { get; set; }
    public DateTime CreatedAt { get; set; }

    public Tournament Tournament { get; set; } = null!;
}
