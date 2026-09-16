using System.ComponentModel.DataAnnotations;

namespace Zettel.Api.Dto.Integrations;

// Контракт импорта участников из Hemagon (АР-18, спека §6.3). Сервер применяет только то,
// что перечислено в `Items`, и только с указанным там действием (инвариант 61).

public record ImportParticipantsRequest(
    ImportSourceRequest? Source,
    // Проставить турниру пару идентификаторов Hemagon из `Source` (инвариант 60).
    bool BindTournament,
    [Required] List<ImportItemRequest> Items);

public record ImportSourceRequest(
    [MaxLength(100)] string HemagonTournament,
    [MaxLength(100)] string HemagonNomination);

/// <summary>
/// Одна строка ростера с решением организатора. `create` — завести бойца и зарегистрировать;
/// `link` — привязать к существующему (`FighterId` обязателен) и зарегистрировать;
/// `skip` — не делать ничего.
/// </summary>
public record ImportItemRequest(
    [Required] string Action,
    [Required][MaxLength(24)] string HemagonId,
    [MaxLength(100)] string? Username,
    [MaxLength(100)] string? FirstName,
    [MaxLength(100)] string? LastName,
    [MaxLength(200)] string? Club,
    Guid? FighterId,
    int? Seed);

public record ImportResultResponse(
    List<ImportedFighterResponse> Created,
    List<ImportedFighterResponse> Linked,
    // Сколько строк добавлено в участники турнира.
    int Registered,
    // Сколько строк не сделали ничего: `skip` плюс уже зарегистрированные.
    int Skipped,
    List<ImportConflictResponse> Conflicts);

public record ImportedFighterResponse(string HemagonId, Guid FighterId);

/// <summary>
/// `alreadyRegistered` — не ошибка: строка пропущена, остальные применены. Остальные причины
/// (`hemagonIdTaken`, `fighterAlreadyLinked`, `fighterNotFound`, `invalidHemagonId`,
/// `duplicateInRequest`, `unknownAction`, `missingName`) — 409, не применяется ничего.
/// </summary>
public record ImportConflictResponse(string HemagonId, string Reason, string Details);
