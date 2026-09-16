using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Zettel.Api.Common;
using Zettel.Api.Dto.Integrations;
using Zettel.Domain.Entities;
using Zettel.Domain.Integrations;
using Zettel.Infrastructure.Persistence;

namespace Zettel.Api.Controllers;

/// <summary>
/// Превью импорта участников из Hemagon (АР-18, спека §6.1–6.2). Оба эндпоинта read-only:
/// в базу они не пишут ничего (инвариант 61) — применяет импорт, и только присланные строки.
/// </summary>
[ApiController]
[Route("api/v1/integrations/hemagon")]
public class HemagonIntegrationController(IHemagonClient hemagon, TournamentDbContext db) : ControllerBase
{
    [HttpGet("tournaments/{slug}")]
    public async Task<IActionResult> GetTournament(string slug, CancellationToken ct)
    {
        if (!HemagonNames.IsValidSlug(slug)) return InvalidSlug(nameof(slug), slug);

        HemagonTournament? tournament;
        try
        {
            tournament = await hemagon.GetTournamentAsync(slug, ct);
        }
        catch (HemagonUnavailableException e)
        {
            return Upstream(e);
        }

        if (tournament is null)
            return Problem(
                $"Hemagon has no tournament with slug '{slug}'.",
                title: "Tournament not found in Hemagon",
                statusCode: 404);

        return Ok(new HemagonTournamentResponse(
            tournament.Slug, tournament.Title,
            tournament.DateStart, tournament.DateEnd,
            tournament.City, tournament.Country, tournament.State,
            tournament.Nominations
                .Select(n => new HemagonNominationResponse(
                    n.Slug, n.Title, n.Weapon, n.RequestsCount, n.Finished))
                .ToList()));
    }

    [HttpGet("tournaments/{slug}/nominations/{nominationSlug}/roster")]
    public async Task<IActionResult> GetRoster(
        string slug,
        string nominationSlug,
        [FromQuery] Guid? tournamentId,
        [FromQuery] bool? enrich,
        CancellationToken ct)
    {
        if (!HemagonNames.IsValidSlug(slug)) return InvalidSlug(nameof(slug), slug);
        if (!HemagonNames.IsValidSlug(nominationSlug)) return InvalidSlug(nameof(nominationSlug), nominationSlug);

        // Турнир Zettel нужен только для сопоставлений; без него превью тоже осмысленно —
        // организатор просто увидит список без предложений «связать».
        Tournament? target = null;
        if (tournamentId is not null)
        {
            target = await db.Tournaments.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == tournamentId.Value, ct);
            if (target is null) return NotFound();
        }

        HemagonTournament? hemagonTournament;
        IReadOnlyList<HemagonRequest>? roster;
        try
        {
            hemagonTournament = await hemagon.GetTournamentAsync(slug, ct);
            if (hemagonTournament is null)
                return Problem(
                    $"Hemagon has no tournament with slug '{slug}'.",
                    title: "Tournament not found in Hemagon",
                    statusCode: 404);

            roster = await hemagon.GetRosterAsync(nominationSlug, slug, ct);
        }
        catch (HemagonUnavailableException e)
        {
            return Upstream(e);
        }

        if (roster is null)
            return Problem(
                $"Hemagon has no nomination '{nominationSlug}' in tournament '{slug}'.",
                title: "Nomination not found in Hemagon",
                statusCode: 404);

        var nomination = hemagonTournament.Nominations.FirstOrDefault(n => n.Slug == nominationSlug);

        // По умолчанию обогащаем: организатор должен видеть в превью те самые имя и фамилию,
        // что уйдут в базу (спека §7.2). Отключается явным ?enrich=false.
        var enrichProfiles = enrich ?? true;

        var profiles = new Dictionary<string, HemagonProfile>(StringComparer.Ordinal);
        if (enrichProfiles && roster.Count > 0)
        {
            try
            {
                profiles = (await hemagon.GetProfilesAsync(
                        roster.Select(r => r.Username).ToList(), ct))
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            }
            catch (HemagonUnavailableException)
            {
                // Обогащение — улучшение, а не условие: без него превью показывает имена,
                // разобранные эвристикой, и честно помечает себя degraded.
            }
        }

        var matcher = await BuildMatcherAsync(target, ct);

        var entries = roster
            .Select(request => BuildEntry(request, profiles.GetValueOrDefault(request.Username), matcher))
            .ToList();

        // degraded — про недотянувшиеся профили, а не про строки без имени. Командная строка
        // имени не имеет по своей природе, и поднимать ею флаг «данные неполные» — ложная тревога.
        var degraded = enrichProfiles && roster.Any(r => !profiles.ContainsKey(r.Username));

        return Ok(new HemagonRosterResponse(
            new HemagonTournamentRef(hemagonTournament.Slug, hemagonTournament.Title),
            new HemagonNominationRef(
                nomination?.Slug ?? nominationSlug,
                nomination?.Title ?? nominationSlug,
                nomination?.Weapon),
            DateTime.UtcNow,
            degraded,
            entries));
    }

    private static HemagonRosterEntryResponse BuildEntry(
        HemagonRequest request, HemagonProfile? profile, FighterMatcher matcher)
    {
        string? first, middle, last;
        string nameSource;

        if (profile is null)
        {
            // Профиль не дотянулся — разбираем строку имени эвристикой (спека §7.2).
            (first, middle, last) = HemagonNames.Split(request.DisplayName);
            nameSource = "split";
        }
        else if (profile.IsTeam)
        {
            // У команды имени и фамилии нет — есть название. Раскладывать его на поля бойца
            // нельзя, иначе в базе появится «Ferox» с фамилией «Falcon». Источник при этом
            // всё равно профиль: то, что полей нет, мы узнали именно из него.
            (first, middle, last) = (null, null, null);
            nameSource = "profile";
        }
        else if (profile.FirstName is not null || profile.LastName is not null)
        {
            (first, middle, last) = (profile.FirstName, profile.MiddleName, profile.LastName);
            nameSource = "profile";
        }
        else
        {
            // Профиль есть, но имя в нём пустое — та же эвристика, что и без профиля.
            (first, middle, last) = HemagonNames.Split(request.DisplayName);
            nameSource = "split";
        }

        var isTeam = profile?.IsTeam ?? false;
        var club = profile?.Club ?? request.Club;

        var members = (profile?.Members ?? [])
            .Select(m =>
            {
                var (mFirst, _, mLast) = HemagonNames.Split(m.DisplayName);
                return new HemagonMemberResponse(
                    m.HemagonId, m.Username, m.DisplayName, mFirst, mLast, m.Club);
            })
            .ToList();

        return new HemagonRosterEntryResponse(
            request.HemagonId, request.Username, request.DisplayName,
            first, middle, last, nameSource,
            club, request.Country, request.State, request.Paid,
            isTeam, members,
            matcher.Suggest(request.HemagonId, first, last, club, isTeam));
    }

    private async Task<FighterMatcher> BuildMatcherAsync(Tournament? target, CancellationToken ct)
    {
        if (target is null) return FighterMatcher.Empty;

        // Справочник бойцов в MVP — сотни строк (ТЗ §8), поэтому читается целиком: так
        // сопоставление по ФИО остаётся одним запросом, а не запросом на строку ростера.
        var fighters = await db.Fighters.AsNoTracking().ToListAsync(ct);
        var registered = await db.TournamentParticipants.AsNoTracking()
            .Where(p => p.TournamentId == target.Id)
            .Select(p => p.ParticipantId)
            .ToListAsync(ct);

        return new FighterMatcher(fighters, registered.ToHashSet());
    }

    private ObjectResult InvalidSlug(string parameter, string value) =>
        Problem(
            $"'{value}' is not a valid Hemagon slug for '{parameter}'. Expected the identifier " +
            "from the tournament address, e.g. 'winterhemacup-2025'.",
            title: "Invalid Hemagon slug",
            statusCode: 400);

    /// <summary>
    /// Отказ чужого сервиса. 504 и 502 различаются намеренно: «подожди и повтори» и
    /// «Hemagon сломался» ведут организатора к разным действиям (спека §6.5).
    /// </summary>
    private ObjectResult Upstream(HemagonUnavailableException e) =>
        Problem(
            e.Message,
            title: e.IsTimeout ? "Hemagon did not respond" : "Hemagon responded unexpectedly",
            statusCode: e.IsTimeout ? 504 : 502);
}

/// <summary>
/// Сопоставление заявки Hemagon с бойцами базы (спека §7.3). Порядок строгий: идентификатор,
/// затем ФИО. Ничего не применяет — только предлагает.
/// </summary>
internal sealed class FighterMatcher
{
    public static readonly FighterMatcher Empty = new([], []);

    private readonly Dictionary<string, Fighter> _byHemagonId;
    private readonly ILookup<string, Fighter> _byPersonKey;
    private readonly HashSet<Guid> _registered;
    private readonly bool _enabled;

    public FighterMatcher(IReadOnlyList<Fighter> fighters, HashSet<Guid> registered)
    {
        _enabled = fighters.Count > 0 || registered.Count > 0;
        _registered = registered;

        _byHemagonId = fighters
            .Where(f => !string.IsNullOrWhiteSpace(f.HemagonId))
            .GroupBy(f => f.HemagonId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        _byPersonKey = fighters.ToLookup(f => HemagonNames.PersonKey(f.FirstName, f.LastName));
    }

    public HemagonSuggestionResponse Suggest(
        string hemagonId, string? firstName, string? lastName, string? club, bool isTeam)
    {
        if (!_enabled) return new HemagonSuggestionResponse("create", null, null);

        if (_byHemagonId.TryGetValue(hemagonId, out var linked))
            return new HemagonSuggestionResponse(
                _registered.Contains(linked.Id) ? "alreadyRegistered" : "linkByHemagonId",
                linked.Id, null);

        // Команды по ФИО не ищутся: у `Team` своего идентификатора Hemagon пока нет (этап 6).
        if (isTeam || string.IsNullOrWhiteSpace(lastName))
            return new HemagonSuggestionResponse("create", null, null);

        var candidates = _byPersonKey[HemagonNames.PersonKey(firstName, lastName)]
            .Select(f => new HemagonCandidateResponse(
                f.Id, f.FirstName, f.LastName, f.Club, HemagonNames.ClubConfirms(f.Club, club)))
            // Подтверждённые клубом — первыми: организатор смотрит сверху вниз.
            .OrderByDescending(c => c.ClubConfirms)
            .ThenBy(c => c.LastName)
            .ToList();

        return candidates.Count == 0
            ? new HemagonSuggestionResponse("create", null, null)
            : new HemagonSuggestionResponse("linkByName", null, candidates);
    }
}
