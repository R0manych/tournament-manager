namespace Zettel.Domain.Entities;

public class Fighter
{
    public Guid Id { get; set; }
    public string FirstName { get; set; } = null!;
    public string LastName { get; set; } = null!;
    public string? Club { get; set; }

    // Идентификаторы Hemagon (АР-18). HemagonId — ключ сопоставления (user._id, 24 hex);
    // HemagonUsername — единственный способ перезапросить профиль: по _id он не открывается.
    public string? HemagonId { get; set; }
    public string? HemagonUsername { get; set; }

    public DateTime CreatedAt { get; set; }
}
