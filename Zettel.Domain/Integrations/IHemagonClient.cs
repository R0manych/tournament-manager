namespace Zettel.Domain.Integrations;

/// <summary>
/// Чтение публичного API Hemagon (АР-18). Интеграция односторонняя: методов записи здесь нет и
/// не будет — инвариант 65.
/// </summary>
/// <remarks>
/// Контракт возврата: <c>null</c> означает «Hemagon ответил 404» — то есть такого слага или
/// профиля у него нет. Недоступность сервиса (таймаут, 5xx, обрыв, неразбираемый JSON) —
/// это <see cref="HemagonUnavailableException"/>. Разделение обязательно: «опечатался в слаге»
/// и «сервис лежит» ведут организатора к разным действиям (спека §6.5).
/// </remarks>
public interface IHemagonClient
{
    Task<HemagonTournament?> GetTournamentAsync(string slug, CancellationToken ct);

    /// <summary>Ростер номинации. Оба слага обязательны: без турнира Hemagon отвечает 404.</summary>
    Task<IReadOnlyList<HemagonRequest>?> GetRosterAsync(
        string nominationSlug, string tournamentSlug, CancellationToken ct);

    /// <summary>
    /// Профиль по <c>username</c>. По <c>_id</c> он не открывается — это проверено, отсюда и
    /// хранение <c>Fighter.HemagonUsername</c> (спека §3.2).
    /// </summary>
    Task<HemagonProfile?> GetProfileAsync(string username, CancellationToken ct);

    /// <summary>
    /// Пачка профилей с ограниченной параллельностью и кэшем. Профиль, которого нет или который
    /// не дотянулся, в результат просто не попадает — вызывающий переходит на эвристику разбора
    /// имени и помечает ответ как degraded (спека §7.2).
    /// </summary>
    Task<IReadOnlyDictionary<string, HemagonProfile>> GetProfilesAsync(
        IReadOnlyCollection<string> usernames, CancellationToken ct);
}

public record HemagonTournament(
    string Slug,
    string Title,
    DateOnly? DateStart,
    DateOnly? DateEnd,
    string? City,
    string? Country,
    string? State,
    IReadOnlyList<HemagonNomination> Nominations);

public record HemagonNomination(
    string Slug,
    string Title,
    string? Weapon,
    int RequestsCount,
    bool Finished);

/// <summary>Заявка на номинацию. <paramref name="State"/> — как есть у Hemagon (`APPROVED` и пр.).</summary>
public record HemagonRequest(
    string HemagonId,
    string Username,
    string DisplayName,
    string? Club,
    string? Country,
    string? State,
    bool Paid);

public record HemagonProfile(
    string HemagonId,
    string Username,
    string DisplayName,
    string? FirstName,
    string? MiddleName,
    string? LastName,
    string? Club,
    string? City,
    bool IsTeam,
    IReadOnlyList<HemagonMember> Members);

/// <summary>Боец в составе команды (`teamMembers[]` профиля с `isTeam: true`).</summary>
public record HemagonMember(
    string HemagonId,
    string Username,
    string DisplayName,
    string? Club);

/// <summary>
/// Hemagon недоступен или ответил неожиданно. <see cref="IsTimeout"/> различает 504 и 502:
/// ждать дальше или чинить — разные решения.
/// </summary>
public sealed class HemagonUnavailableException(string message, bool isTimeout, Exception? inner = null)
    : Exception(message, inner)
{
    public bool IsTimeout { get; } = isTimeout;
}
