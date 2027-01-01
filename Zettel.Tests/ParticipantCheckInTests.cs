using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Zettel.Domain.Entities;
using Zettel.Domain.Enums;
using Zettel.Tests.Infrastructure;

namespace Zettel.Tests;

/// <summary>
/// Подтверждение явки участника (инвариант 66): отдельный от регистрации факт, обе операции
/// идемпотентны, и ни одна не трогает саму регистрацию.
/// </summary>
[Collection(nameof(ZettelApiCollection))]
public class ParticipantCheckInTests(ZettelApiFixture fixture)
{
    [Fact]
    public async Task Новый_участник_явку_не_подтвердил()
    {
        var (tournamentId, fighterId) = await CreateRegisteredFighterAsync();

        Assert.Null((await ParticipantAsync(tournamentId, fighterId)).CheckedInAt);

        var detail = await fixture.CreateClient()
            .GetFromJsonAsync<TournamentDetail>($"/api/v1/tournaments/{tournamentId}");
        Assert.Null(Assert.Single(detail!.Participants).CheckedInAt);
    }

    [Fact]
    public async Task Повторная_отметка_не_сдвигает_время_первой()
    {
        var (tournamentId, fighterId) = await CreateRegisteredFighterAsync();

        Assert.Equal(HttpStatusCode.NoContent, await CheckInAsync(tournamentId, fighterId));
        var first = (await ParticipantAsync(tournamentId, fighterId)).CheckedInAt;
        Assert.NotNull(first);

        Assert.Equal(HttpStatusCode.NoContent, await CheckInAsync(tournamentId, fighterId));
        Assert.Equal(first, (await ParticipantAsync(tournamentId, fighterId)).CheckedInAt);

        var detail = await fixture.CreateClient()
            .GetFromJsonAsync<TournamentDetail>($"/api/v1/tournaments/{tournamentId}");
        Assert.NotNull(Assert.Single(detail!.Participants).CheckedInAt);
    }

    [Fact]
    public async Task Снятие_отметки_оставляет_участника_в_турнире()
    {
        var (tournamentId, fighterId) = await CreateRegisteredFighterAsync();
        await CheckInAsync(tournamentId, fighterId);

        var response = await fixture.CreateClient()
            .DeleteAsync($"/api/v1/tournaments/{tournamentId}/participants/{fighterId}/check-in");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var participant = await ParticipantAsync(tournamentId, fighterId);
        Assert.Null(participant.CheckedInAt);
        Assert.Equal(1, participant.Seed);

        // Снять неотмеченного — тоже не ошибка: DELETE идемпотентен.
        var again = await fixture.CreateClient()
            .DeleteAsync($"/api/v1/tournaments/{tournamentId}/participants/{fighterId}/check-in");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task Отметка_незаявленного_404()
    {
        var (tournamentId, _) = await CreateRegisteredFighterAsync();

        Assert.Equal(HttpStatusCode.NotFound, await CheckInAsync(tournamentId, Guid.NewGuid()));
    }

    private async Task<HttpStatusCode> CheckInAsync(Guid tournamentId, Guid participantId)
    {
        var response = await fixture.CreateClient().PutAsync(
            $"/api/v1/tournaments/{tournamentId}/participants/{participantId}/check-in", null);
        return response.StatusCode;
    }

    private Task<TournamentParticipant> ParticipantAsync(Guid tournamentId, Guid participantId) =>
        fixture.QueryAsync(db => db.TournamentParticipants.AsNoTracking()
            .SingleAsync(p => p.TournamentId == tournamentId && p.ParticipantId == participantId));

    private async Task<(Guid TournamentId, Guid FighterId)> CreateRegisteredFighterAsync()
    {
        var tournamentId = Guid.NewGuid();
        var fighterId = Guid.NewGuid();
        await fixture.ExecuteAsync(db =>
        {
            db.Tournaments.Add(new Tournament
            {
                Id = tournamentId,
                Name = $"Тест {tournamentId:N}",
                StartDate = new DateOnly(2026, 10, 1),
                EndDate = new DateOnly(2026, 10, 1),
                Status = TournamentStatus.Draft,
                ParticipantKind = ParticipantKind.Fighter,
                CreatedAt = DateTime.UtcNow,
            });
            db.Fighters.Add(new Fighter
            {
                Id = fighterId,
                FirstName = "Ольга",
                LastName = "Смирнова",
                CreatedAt = DateTime.UtcNow,
            });
            db.TournamentParticipants.Add(new TournamentParticipant
            {
                TournamentId = tournamentId,
                ParticipantId = fighterId,
                Seed = 1,
                RegisteredAt = DateTime.UtcNow,
            });
            return Task.CompletedTask;
        });
        return (tournamentId, fighterId);
    }

    private record TournamentDetail(List<ParticipantDto> Participants);

    private record ParticipantDto(Guid ParticipantId, DateTime? CheckedInAt);
}
