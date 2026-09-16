using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Zettel.Api.Dto.Integrations;
using Zettel.Domain.Entities;
using Zettel.Domain.Enums;
using Zettel.Tests.Infrastructure;

namespace Zettel.Tests;

/// <summary>
/// Импорт участников из Hemagon (АР-18, спека §6.3), инварианты 59–64. Проверяется не только
/// код ответа, но и то, что легло в базу: правило частичности обещает «при конфликте не
/// применяется ничего», и обещание проверяемо только чтением базы после отказа.
/// </summary>
[Collection(nameof(ZettelApiCollection))]
public class ParticipantImportTests(ZettelApiFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Create_заводит_бойца_с_идентификаторами_и_регистрирует_его()
    {
        var tournamentId = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();

        var result = await ImportAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Create(hemagonId, "Виктор", "Пыжов", "Чёрный лев", seed: 3)]));

        var one = Assert.Single(result.Created);
        Assert.Equal(hemagonId, one.HemagonId);
        Assert.Equal(1, result.Registered);
        Assert.Empty(result.Conflicts);

        var fighter = await FighterAsync(hemagonId);
        Assert.Equal("Пыжов", fighter!.LastName);
        Assert.Equal("Чёрный лев", fighter.Club);
        Assert.Equal("vityara.pyzhov", fighter.HemagonUsername);

        var participant = await fixture.QueryAsync(db => db.TournamentParticipants
            .SingleAsync(p => p.TournamentId == tournamentId && p.ParticipantId == fighter.Id));
        Assert.Equal(3, participant.Seed);
    }

    [Fact]
    public async Task Повторный_импорт_той_же_строки_не_создаёт_второго_бойца()
    {
        var tournamentId = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();
        var request = new ImportParticipantsRequest(null, false, [Create(hemagonId, "Иван", "Иванов")]);

        await ImportAsync(tournamentId, request);
        var (status, repeated) = await ImportRawAsync(tournamentId, request);

        // Повторное `create` — признак устаревшего превью: боец уже связан. Молча превращать
        // его в `link` нельзя, это решение организатора (инвариант 61).
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("hemagonIdTaken", Assert.Single(repeated!.Conflicts).Reason);
        Assert.Equal(1, await CountFightersAsync(hemagonId));
    }

    [Fact]
    public async Task Свежее_превью_после_импорта_даёт_link_и_не_дублирует_участника()
    {
        var tournamentId = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();
        await ImportAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Create(hemagonId, "Пётр", "Петров")]));
        var fighter = await FighterAsync(hemagonId);

        var result = await ImportAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Link(hemagonId, fighter!.Id)]));

        // Инвариант 62: идемпотентность по HemagonId.
        Assert.Equal(0, result.Registered);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("alreadyRegistered", Assert.Single(result.Conflicts).Reason);
        Assert.Equal(1, await CountParticipantsAsync(tournamentId));
    }

    [Fact]
    public async Task Link_пишет_только_идентификаторы_и_не_трогает_имя_и_клуб()
    {
        var tournamentId = await CreateTournamentAsync();
        var fighterId = await CreateFighterAsync("Анна", "Иванова-Петрова", "Белый Отряд");
        var hemagonId = NewHemagonId();

        var result = await ImportAsync(tournamentId, new ImportParticipantsRequest(
            null, false,
            [Link(hemagonId, fighterId) with { FirstName = "Аня", LastName = "Иванова", Club = "Другой клуб" }]));

        Assert.Single(result.Linked);
        Assert.Equal(1, result.Registered);

        // Инвариант 63: в базе остаётся то, что организатор выправил руками.
        var fighter = await fixture.QueryAsync(db => db.Fighters.SingleAsync(f => f.Id == fighterId));
        Assert.Equal("Анна", fighter.FirstName);
        Assert.Equal("Иванова-Петрова", fighter.LastName);
        Assert.Equal("Белый Отряд", fighter.Club);
        Assert.Equal(hemagonId, fighter.HemagonId);
    }

    [Fact]
    public async Task Link_на_бойца_с_другим_профилем_Hemagon_отклоняется()
    {
        var tournamentId = await CreateTournamentAsync();
        var fighterId = await CreateFighterAsync("Сергей", "Сергеев", hemagonId: NewHemagonId());

        var (status, result) = await ImportRawAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Link(NewHemagonId(), fighterId)]));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("fighterAlreadyLinked", Assert.Single(result!.Conflicts).Reason);
        Assert.Equal(0, await CountParticipantsAsync(tournamentId));
    }

    [Fact]
    public async Task Одна_блокирующая_строка_отменяет_весь_импорт()
    {
        var tournamentId = await CreateTournamentAsync();
        var good = NewHemagonId();

        var (status, result) = await ImportRawAsync(tournamentId, new ImportParticipantsRequest(
            null, false,
            [
                Create(good, "Хороший", "Боец"),
                Create("не-hex-идентификатор", "Плохой", "Боец"),
            ]));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("invalidHemagonId", Assert.Single(result!.Conflicts).Reason);

        // Главное обещание правила частичности: наполовину применённый импорт хуже
        // неприменённого, поэтому хорошая строка тоже не записана.
        Assert.Equal(0, await CountFightersAsync(good));
        Assert.Equal(0, await CountParticipantsAsync(tournamentId));
    }

    [Fact]
    public async Task Один_и_тот_же_идентификатор_дважды_в_запросе_отклоняется()
    {
        var tournamentId = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();

        var (status, result) = await ImportRawAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Create(hemagonId, "Первый", "Боец"), Create(hemagonId, "Второй", "Боец")]));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("duplicateInRequest", Assert.Single(result!.Conflicts).Reason);
        Assert.Equal(0, await CountFightersAsync(hemagonId));
    }

    [Fact]
    public async Task Create_без_фамилии_отклоняется()
    {
        var tournamentId = await CreateTournamentAsync();

        var (status, result) = await ImportRawAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [Create(NewHemagonId(), "Только имя", null)]));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("missingName", Assert.Single(result!.Conflicts).Reason);
    }

    [Fact]
    public async Task Skip_не_делает_ничего()
    {
        var tournamentId = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();

        var result = await ImportAsync(tournamentId, new ImportParticipantsRequest(
            null, false, [new ImportItemRequest("skip", hemagonId, null, null, null, null, null, null)]));

        Assert.Empty(result.Created);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, await CountFightersAsync(hemagonId));
    }

    [Fact]
    public async Task BindTournament_проставляет_пару_идентификаторов()
    {
        var tournamentId = await CreateTournamentAsync();
        var nomination = $"nomination-{Guid.NewGuid():N}"[..20];

        await ImportAsync(tournamentId, new ImportParticipantsRequest(
            new ImportSourceRequest("winterhemacup-2025", nomination), true,
            [Create(NewHemagonId(), "Марк", "Маркин")]));

        var tournament = await fixture.QueryAsync(db => db.Tournaments.SingleAsync(t => t.Id == tournamentId));
        Assert.Equal("winterhemacup-2025", tournament.HemagonTournamentId);
        Assert.Equal(nomination, tournament.HemagonNominationId);
    }

    [Fact]
    public async Task Одна_номинация_не_импортируется_во_второй_турнир()
    {
        var nomination = $"nomination-{Guid.NewGuid():N}"[..20];
        var first = await CreateTournamentAsync();
        await ImportAsync(first, new ImportParticipantsRequest(
            new ImportSourceRequest("winterhemacup-2025", nomination), true, []));

        var second = await CreateTournamentAsync();
        var hemagonId = NewHemagonId();
        var response = await Client().PostAsJsonAsync(
            $"/api/v1/tournaments/{second}/participants/import",
            new ImportParticipantsRequest(
                new ImportSourceRequest("winterhemacup-2025", nomination), true,
                [Create(hemagonId, "Лишний", "Боец")]),
            Json);

        // Инвариант 60. Проверка идёт до записей, поэтому боец тоже не создан.
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await CountFightersAsync(hemagonId));
    }

    [Fact]
    public async Task В_командный_турнир_плоский_ростер_не_импортируется()
    {
        var tournamentId = await CreateTournamentAsync(ParticipantKind.Team);
        var hemagonId = NewHemagonId();

        var response = await Client().PostAsJsonAsync(
            $"/api/v1/tournaments/{tournamentId}/participants/import",
            new ImportParticipantsRequest(null, false, [Create(hemagonId, "Боец", "Одиночный")]),
            Json);

        // Инвариант 64: отказ, а не молчаливое создание бойцов вместо команд.
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await CountFightersAsync(hemagonId));
    }

    [Fact]
    public async Task Импорт_в_несуществующий_турнир_даёт_404()
    {
        var response = await Client().PostAsJsonAsync(
            $"/api/v1/tournaments/{Guid.NewGuid()}/participants/import",
            new ImportParticipantsRequest(null, false, []), Json);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ── Вспомогательное ─────────────────────────────────────────────────────

    private HttpClient Client() => fixture.CreateClient();

    private static string NewHemagonId() => Guid.NewGuid().ToString("N")[..24];

    private static ImportItemRequest Create(
        string hemagonId, string? first, string? last, string? club = null, int? seed = null) =>
        new("create", hemagonId, "vityara.pyzhov", first, last, club, null, seed);

    private static ImportItemRequest Link(string hemagonId, Guid fighterId) =>
        new("link", hemagonId, "linked.user", null, null, null, fighterId, null);

    private async Task<ImportResultResponse> ImportAsync(Guid tournamentId, ImportParticipantsRequest req)
    {
        var (status, result) = await ImportRawAsync(tournamentId, req);
        Assert.Equal(HttpStatusCode.OK, status);
        return result!;
    }

    private async Task<(HttpStatusCode Status, ImportResultResponse? Result)> ImportRawAsync(
        Guid tournamentId, ImportParticipantsRequest req)
    {
        var response = await Client().PostAsJsonAsync(
            $"/api/v1/tournaments/{tournamentId}/participants/import", req, Json);

        var result = response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict
            ? await response.Content.ReadFromJsonAsync<ImportResultResponse>(Json)
            : null;

        return (response.StatusCode, result);
    }

    private async Task<Guid> CreateTournamentAsync(ParticipantKind kind = ParticipantKind.Fighter)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteAsync(db =>
        {
            db.Tournaments.Add(new Tournament
            {
                Id = id,
                Name = $"Тест {id:N}",
                StartDate = new DateOnly(2026, 10, 1),
                EndDate = new DateOnly(2026, 10, 1),
                Status = TournamentStatus.Draft,
                ParticipantKind = kind,
                CreatedAt = DateTime.UtcNow,
            });
            return Task.CompletedTask;
        });
        return id;
    }

    private async Task<Guid> CreateFighterAsync(
        string first, string last, string? club = null, string? hemagonId = null)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteAsync(db =>
        {
            db.Fighters.Add(new Fighter
            {
                Id = id,
                FirstName = first,
                LastName = last,
                Club = club,
                HemagonId = hemagonId,
                CreatedAt = DateTime.UtcNow,
            });
            return Task.CompletedTask;
        });
        return id;
    }

    private Task<Fighter?> FighterAsync(string hemagonId) =>
        fixture.QueryAsync(db => db.Fighters.SingleOrDefaultAsync(f => f.HemagonId == hemagonId));

    private Task<int> CountFightersAsync(string hemagonId) =>
        fixture.QueryAsync(db => db.Fighters.CountAsync(f => f.HemagonId == hemagonId));

    private Task<int> CountParticipantsAsync(Guid tournamentId) =>
        fixture.QueryAsync(db => db.TournamentParticipants.CountAsync(p => p.TournamentId == tournamentId));
}
