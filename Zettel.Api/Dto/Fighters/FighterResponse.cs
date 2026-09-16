namespace Zettel.Api.Dto.Fighters;

public record FighterResponse(
    Guid Id,
    string FirstName,
    string LastName,
    string? Club,
    DateTime CreatedAt,
    // Идентификаторы Hemagon (АР-18). Только на чтение: проставляются импортом,
    // через CreateFighterRequest не редактируются.
    string? HemagonId,
    string? HemagonUsername);
