namespace Zettel.Domain.Entities;

public class TournamentParticipant
{
    public Guid TournamentId { get; set; }
    public Guid ParticipantId { get; set; }
    public int? Seed { get; set; }
    public DateTime RegisteredAt { get; set; }

    /// <summary>
    /// Явка подтверждена на месте (инвариант 66). <c>null</c> — заявлен, но не отмечен.
    /// Регистрация и явка — разные факты: заявляются заранее, приходят в день турнира.
    /// </summary>
    public DateTime? CheckedInAt { get; set; }

    public Tournament Tournament { get; set; } = null!;
}
