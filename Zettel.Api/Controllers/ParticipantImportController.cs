using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Zettel.Api.Common;
using Zettel.Api.Dto.Integrations;
using Zettel.Domain.Entities;
using Zettel.Domain.Enums;
using Zettel.Infrastructure.Persistence;

namespace Zettel.Api.Controllers;

/// <summary>
/// Применение импорта участников из Hemagon (АР-18, спека §6.3). Отдельный контроллер, а не метод
/// в <see cref="TournamentsController"/>: разбор конфликтов и правила связывания — своя тема,
/// и мешать её с CRUD турнира значит растить и без того длинный файл.
/// </summary>
[ApiController]
[Route("api/v1/tournaments")]
public class ParticipantImportController(TournamentDbContext db) : ControllerBase
{
    /// <summary>Защита от абсурдных тел: самая большая номинация Hemagon — десятки заявок.</summary>
    private const int MaxItems = 500;

    private const string ActionCreate = "create";
    private const string ActionLink = "link";
    private const string ActionSkip = "skip";

    [HttpPost("{id:guid}/participants/import")]
    public async Task<IActionResult> Import(
        Guid id, ImportParticipantsRequest req, CancellationToken ct)
    {
        var tournament = await db.Tournaments.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tournament is null) return NotFound();

        var items = req.Items ?? [];
        if (items.Count > MaxItems)
            return Problem(
                $"Import accepts at most {MaxItems} rows, got {items.Count}.",
                title: "Too many rows", statusCode: 400);

        // Инвариант 64: командный импорт — этап 6 спеки. Пока в командный турнир этот эндпоинт
        // не пишет вовсе: у `Team` нет идентификатора Hemagon, а состав 3×1..3 требует своих
        // правил. Молчаливо создать бойцов вместо команд было бы хуже отказа.
        if (tournament.ParticipantKind != ParticipantKind.Fighter)
            return Problem(
                "This tournament registers teams; importing a flat roster of fighters into it " +
                "is not supported yet (stage 6 of the Hemagon spec).",
                title: "Participant kind mismatch", statusCode: 409);

        var hemagonIds = items.Select(i => i.HemagonId).Where(x => x is not null).ToList();

        var fightersByHemagonId = await db.Fighters
            .Where(f => f.HemagonId != null && hemagonIds.Contains(f.HemagonId))
            .ToDictionaryAsync(f => f.HemagonId!, f => f, StringComparer.Ordinal, ct);

        var requestedFighterIds = items
            .Where(i => i.FighterId is not null)
            .Select(i => i.FighterId!.Value)
            .ToList();

        var fightersById = await db.Fighters
            .Where(f => requestedFighterIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f, ct);

        var registeredIds = (await db.TournamentParticipants
                .Where(p => p.TournamentId == id)
                .Select(p => p.ParticipantId)
                .ToListAsync(ct))
            .ToHashSet();

        // ── Сначала валидируем всё, потом пишем одной пачкой ────────────────────
        // Наполовину применённый импорт хуже неприменённого: второй запуск придётся
        // разбирать глазами (спека §6.3, правило частичности).
        var conflicts = new List<ImportConflictResponse>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var blocking = false;

        void Block(string hemagonId, string reason, string details)
        {
            conflicts.Add(new ImportConflictResponse(hemagonId, reason, details));
            blocking = true;
        }

        foreach (var item in items)
        {
            var hemagonId = item.HemagonId ?? string.Empty;

            if (!HemagonNames.IsValidHemagonId(hemagonId))
            {
                Block(hemagonId, "invalidHemagonId",
                    "Expected a 24-character lowercase hex identifier from Hemagon.");
                continue;
            }

            if (!seen.Add(hemagonId))
            {
                Block(hemagonId, "duplicateInRequest",
                    "The same Hemagon identifier appears more than once in this request.");
                continue;
            }

            var action = item.Action?.Trim().ToLowerInvariant();
            var existingByHemagonId = fightersByHemagonId.GetValueOrDefault(hemagonId);

            switch (action)
            {
                case ActionSkip:
                    break;

                case ActionCreate:
                    if (existingByHemagonId is not null)
                        // Превью устарело: пока организатор смотрел на список, боец завёлся.
                        // Молча превращать `create` в `link` нельзя — это решение организатора.
                        Block(hemagonId, "hemagonIdTaken",
                            $"Fighter {existingByHemagonId.Id} is already linked to this Hemagon " +
                            "user; re-run the preview and link instead of creating.");
                    else if (string.IsNullOrWhiteSpace(item.FirstName) || string.IsNullOrWhiteSpace(item.LastName))
                        Block(hemagonId, "missingName",
                            "Both firstName and lastName are required to create a fighter.");
                    break;

                case ActionLink:
                    if (item.FighterId is null)
                    {
                        Block(hemagonId, "fighterNotFound", "Action 'link' requires fighterId.");
                        break;
                    }

                    var target = fightersById.GetValueOrDefault(item.FighterId.Value);
                    if (target is null)
                        Block(hemagonId, "fighterNotFound", $"Fighter {item.FighterId} does not exist.");
                    else if (existingByHemagonId is not null && existingByHemagonId.Id != target.Id)
                        Block(hemagonId, "hemagonIdTaken",
                            $"This Hemagon user is already linked to fighter {existingByHemagonId.Id}.");
                    else if (!string.IsNullOrEmpty(target.HemagonId) && target.HemagonId != hemagonId)
                        // Инвариант 59 в обратную сторону: у бойца уже свой Hemagon-профиль.
                        Block(hemagonId, "fighterAlreadyLinked",
                            $"Fighter {target.Id} is already linked to Hemagon user {target.HemagonId}.");
                    break;

                default:
                    Block(hemagonId, "unknownAction",
                        $"Unknown action '{item.Action}'. Expected 'create', 'link' or 'skip'.");
                    break;
            }
        }

        if (req.BindTournament)
        {
            var bindError = await ValidateBindingAsync(tournament, req.Source, ct);
            if (bindError is not null)
                return Problem(bindError, title: "Cannot bind tournament to Hemagon", statusCode: 409);
        }

        if (blocking)
            return Conflict(new ImportResultResponse([], [], 0, 0, conflicts));

        // ── Применяем ───────────────────────────────────────────────────────────
        var created = new List<ImportedFighterResponse>();
        var linked = new List<ImportedFighterResponse>();
        var registered = 0;
        var skipped = 0;
        var now = DateTime.UtcNow;

        foreach (var item in items)
        {
            var hemagonId = item.HemagonId;
            var action = item.Action.Trim().ToLowerInvariant();

            if (action == ActionSkip)
            {
                skipped++;
                continue;
            }

            Fighter fighter;
            if (action == ActionCreate)
            {
                fighter = new Fighter
                {
                    Id = Guid.NewGuid(),
                    FirstName = item.FirstName!.Trim(),
                    LastName = item.LastName!.Trim(),
                    Club = string.IsNullOrWhiteSpace(item.Club) ? null : item.Club.Trim(),
                    HemagonId = hemagonId,
                    HemagonUsername = Trim(item.Username),
                    CreatedAt = now,
                };
                db.Fighters.Add(fighter);
                created.Add(new ImportedFighterResponse(hemagonId, fighter.Id));
            }
            else
            {
                fighter = fightersById[item.FighterId!.Value];

                // Инвариант 63: связывание пишет только идентификаторы. ФИО и клуб у бойца
                // могли быть выправлены руками, и импорт не вправе это откатывать.
                if (string.IsNullOrEmpty(fighter.HemagonId))
                {
                    fighter.HemagonId = hemagonId;
                    fighter.HemagonUsername = Trim(item.Username);
                    linked.Add(new ImportedFighterResponse(hemagonId, fighter.Id));
                }
                else if (string.IsNullOrEmpty(fighter.HemagonUsername))
                {
                    // Идентификатор тот же (иначе строка была бы заблокирована выше), но
                    // дескриптора нет — дописываем: без него профиль не перезапросить.
                    fighter.HemagonUsername = Trim(item.Username);
                }
            }

            if (registeredIds.Contains(fighter.Id))
            {
                // Инвариант 62: повторный импорт того же ростера ничего не дублирует.
                skipped++;
                conflicts.Add(new ImportConflictResponse(
                    hemagonId, "alreadyRegistered",
                    $"Fighter {fighter.Id} is already a participant of this tournament."));
                continue;
            }

            db.TournamentParticipants.Add(new TournamentParticipant
            {
                TournamentId = id,
                ParticipantId = fighter.Id,
                Seed = item.Seed,
                RegisteredAt = now,
            });
            registeredIds.Add(fighter.Id);
            registered++;
        }

        if (req.BindTournament && req.Source is not null)
        {
            tournament.HemagonTournamentId = req.Source.HemagonTournament.Trim();
            tournament.HemagonNominationId = req.Source.HemagonNomination.Trim();
        }

        await db.SaveChangesAsync(ct);

        return Ok(new ImportResultResponse(created, linked, registered, skipped, conflicts));
    }

    /// <summary>
    /// Инвариант 60: пара заполняется целиком и занимается не более чем одним турниром.
    /// Проверяется до записей — иначе часть импорта уже легла бы, а привязка упала.
    /// </summary>
    private async Task<string?> ValidateBindingAsync(
        Tournament tournament, ImportSourceRequest? source, CancellationToken ct)
    {
        if (source is null ||
            string.IsNullOrWhiteSpace(source.HemagonTournament) ||
            string.IsNullOrWhiteSpace(source.HemagonNomination))
            return "bindTournament requires both source.hemagonTournament and source.hemagonNomination.";

        var slug = source.HemagonTournament.Trim();
        var nomination = source.HemagonNomination.Trim();

        if (!HemagonNames.IsValidSlug(slug) || !HemagonNames.IsValidSlug(nomination))
            return "source.hemagonTournament and source.hemagonNomination must be Hemagon slugs.";

        var owner = await db.Tournaments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                t => t.HemagonTournamentId == slug &&
                     t.HemagonNominationId == nomination &&
                     t.Id != tournament.Id,
                ct);

        return owner is null
            ? null
            : $"Hemagon nomination '{slug}/{nomination}' is already imported into tournament {owner.Id}.";
    }

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
