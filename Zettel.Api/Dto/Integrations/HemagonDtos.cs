namespace Zettel.Api.Dto.Integrations;

// Контракт превью импорта из Hemagon (АР-18, спека §6.1–6.2). Всё только на чтение:
// эти эндпоинты в базу не пишут (инвариант 61).

public record HemagonTournamentResponse(
    string Slug,
    string Title,
    DateOnly? DateStart,
    DateOnly? DateEnd,
    string? City,
    string? Country,
    string? State,
    List<HemagonNominationResponse> Nominations);

public record HemagonNominationResponse(
    string Slug,
    string Title,
    string? Weapon,
    int RequestsCount,
    bool Finished);

public record HemagonTournamentRef(string Slug, string Title);

public record HemagonNominationRef(string Slug, string Title, string? Weapon);

public record HemagonRosterResponse(
    HemagonTournamentRef Tournament,
    HemagonNominationRef Nomination,
    DateTime FetchedAt,
    // Хотя бы один профиль не дотянулся — часть имён разобрана эвристикой.
    bool Degraded,
    List<HemagonRosterEntryResponse> Entries);

public record HemagonRosterEntryResponse(
    string HemagonId,
    string Username,
    string DisplayName,
    string? FirstName,
    string? MiddleName,
    string? LastName,
    // `profile` — поля пришли из профиля Hemagon; `split` — разобраны эвристикой.
    string NameSource,
    string? Club,
    string? Country,
    string? State,
    bool Paid,
    bool IsTeam,
    List<HemagonMemberResponse> Members,
    HemagonSuggestionResponse Suggestion);

public record HemagonMemberResponse(
    string HemagonId,
    string Username,
    string DisplayName,
    string? FirstName,
    string? LastName,
    string? Club);

/// <summary>
/// Предложение сервера, а не решение: применяется только то, что организатор явно пришлёт
/// в импорт (инвариант 61). `alreadyRegistered` | `linkByHemagonId` | `linkByName` | `create`.
/// </summary>
public record HemagonSuggestionResponse(
    string Kind,
    Guid? FighterId,
    List<HemagonCandidateResponse>? Candidates);

public record HemagonCandidateResponse(
    Guid FighterId,
    string FirstName,
    string LastName,
    string? Club,
    // Клуб бойца совпал с клубом заявки — совпадение по ФИО подтверждено ещё и клубом.
    bool ClubConfirms);
