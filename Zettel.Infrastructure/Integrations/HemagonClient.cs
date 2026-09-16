using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Zettel.Domain.Integrations;

namespace Zettel.Infrastructure.Integrations;

/// <summary>
/// Клиент публичного API Hemagon (АР-18). Весь разбор чужого JSON живёт здесь: когда Hemagon
/// сменит формат — а он недокументирован и может сменить его молча — чинить придётся один файл.
/// </summary>
public sealed class HemagonClient(HttpClient http, IMemoryCache cache) : IHemagonClient
{
    /// <summary>Профили запрашиваются пачками по числу заявок; кэш снимает повторы между превью.</summary>
    private static readonly TimeSpan ProfileCacheTtl = TimeSpan.FromMinutes(15);

    /// <summary>Ограничение параллельности: чужой сервис, а выигрыш дальше всё равно плоский.</summary>
    private const int MaxParallelProfiles = 6;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<HemagonTournament?> GetTournamentAsync(string slug, CancellationToken ct)
    {
        var dto = await GetAsync<TournamentDto>($"tournaments/{Uri.EscapeDataString(slug)}", ct);
        if (dto is null) return null;

        var nominations = (dto.Nominations ?? [])
            .Where(n => !string.IsNullOrWhiteSpace(n.IdString))
            .Select(n => new HemagonNomination(
                n.IdString!, n.Title ?? n.IdString!, n.Weapon?.Title, n.RequestsLength, n.Finished))
            .ToList();

        return new HemagonTournament(
            dto.IdString ?? slug,
            dto.Title ?? slug,
            ParseDate(dto.DateStart),
            ParseDate(dto.DateEnd),
            dto.City?.Label,
            dto.Country?.Label,
            dto.State,
            nominations);
    }

    public async Task<IReadOnlyList<HemagonRequest>?> GetRosterAsync(
        string nominationSlug, string tournamentSlug, CancellationToken ct)
    {
        var path = $"nominations/{Uri.EscapeDataString(nominationSlug)}/requests" +
                   $"?tournament={Uri.EscapeDataString(tournamentSlug)}";

        var dto = await GetAsync<List<RequestDto>>(path, ct);
        if (dto is null) return null;

        // Заявка без пользователя для нас бессмысленна: сопоставлять нечего.
        return dto
            .Where(r => r.User is { Id.Length: > 0, Username.Length: > 0 })
            .Select(r => new HemagonRequest(
                r.User!.Id!, r.User.Username!, r.User.Name ?? r.User.Username!,
                r.User.Club?.Title, r.User.Country?.Label, r.State, r.Paid))
            .ToList();
    }

    public async Task<HemagonProfile?> GetProfileAsync(string username, CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey(username), out HemagonProfile? cached)) return cached;

        var dto = await GetAsync<ProfileDto>($"users/{Uri.EscapeDataString(username)}", ct);
        if (dto is null) return null;

        var members = (dto.TeamMembers ?? [])
            .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Username))
            .Select(m => new HemagonMember(m.Id!, m.Username!, m.Name ?? m.Username!, m.Club?.Title))
            .ToList();

        // У команды `firstName` держит название целиком, а `lastName` пуст — раскладывать
        // это на имя и фамилию нельзя, поэтому у команд поля имени остаются пустыми.
        var profile = new HemagonProfile(
            dto.Id ?? string.Empty,
            dto.Username ?? username,
            dto.Name ?? dto.Username ?? username,
            dto.IsTeam ? null : Trim(dto.FirstName),
            dto.IsTeam ? null : Trim(dto.MiddleName),
            dto.IsTeam ? null : Trim(dto.LastName),
            dto.Club?.Title,
            dto.City?.Label,
            dto.IsTeam,
            members);

        cache.Set(CacheKey(username), profile, ProfileCacheTtl);
        return profile;
    }

    public async Task<IReadOnlyDictionary<string, HemagonProfile>> GetProfilesAsync(
        IReadOnlyCollection<string> usernames, CancellationToken ct)
    {
        var result = new Dictionary<string, HemagonProfile>(StringComparer.Ordinal);
        if (usernames.Count == 0) return result;

        var gate = new SemaphoreSlim(MaxParallelProfiles);
        var found = new List<HemagonProfile>();
        var sync = new object();

        async Task FetchAsync(string username)
        {
            await gate.WaitAsync(ct);
            try
            {
                // Единичный отказ не рушит всё превью: строка просто уедет на эвристику
                // разбора имени, а ответ пометится degraded (спека §7.2).
                var profile = await GetProfileAsync(username, ct);
                if (profile is null) return;
                lock (sync) found.Add(profile);
            }
            catch (HemagonUnavailableException)
            {
                // намеренно проглатываем — см. выше
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(usernames.Distinct(StringComparer.Ordinal).Select(FetchAsync));

        foreach (var profile in found) result[profile.Username] = profile;
        return result;
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct) where T : class
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(path, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new HemagonUnavailableException("Hemagon did not respond in time.", true, e);
        }
        catch (HttpRequestException e)
        {
            throw new HemagonUnavailableException("Hemagon is unreachable.", false, e);
        }

        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;

            if (!response.IsSuccessStatusCode)
                throw new HemagonUnavailableException(
                    $"Hemagon responded with {(int)response.StatusCode}.", false);

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, ct);
            }
            catch (JsonException e)
            {
                throw new HemagonUnavailableException("Hemagon returned unreadable JSON.", false, e);
            }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new HemagonUnavailableException("Hemagon did not respond in time.", true, e);
            }
        }
    }

    private static string CacheKey(string username) => $"hemagon:user:{username}";

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Даты приходят как ISO-время в UTC; в модели нужна только дата.</summary>
    private static DateOnly? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? DateOnly.FromDateTime(parsed.UtcDateTime) : null;

    // ── Форма ответов Hemagon ───────────────────────────────────────────────
    // Только те поля, что реально используются. Всё остальное игнорируется: их ответы несут
    // на порядок больше (рейтинги, история выступлений, пути к картинкам).

    private sealed record LabelDto(string? Label, string? Value);

    private sealed record ClubDto(string? Title);

    private sealed record WeaponDto(string? Title);

    private sealed record NominationDto(
        [property: JsonPropertyName("idString")] string? IdString,
        string? Title,
        WeaponDto? Weapon,
        int RequestsLength,
        bool Finished);

    private sealed record TournamentDto(
        [property: JsonPropertyName("idString")] string? IdString,
        string? Title,
        string? DateStart,
        string? DateEnd,
        LabelDto? City,
        LabelDto? Country,
        string? State,
        List<NominationDto>? Nominations);

    private sealed record UserDto(
        [property: JsonPropertyName("_id")] string? Id,
        string? Username,
        string? Name,
        ClubDto? Club,
        LabelDto? Country);

    private sealed record RequestDto(UserDto? User, string? State, bool Paid);

    private sealed record MemberDto(
        [property: JsonPropertyName("_id")] string? Id,
        string? Username,
        string? Name,
        ClubDto? Club);

    private sealed record ProfileDto(
        [property: JsonPropertyName("_id")] string? Id,
        string? Username,
        string? Name,
        string? FirstName,
        string? MiddleName,
        string? LastName,
        ClubDto? Club,
        LabelDto? City,
        bool IsTeam,
        List<MemberDto>? TeamMembers);
}
