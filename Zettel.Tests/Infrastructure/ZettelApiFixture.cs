using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Xunit;
using Zettel.Infrastructure.Persistence;

namespace Zettel.Tests.Infrastructure;

/// <summary>
/// Поднимает одноразовый PostgreSQL в контейнере и API поверх него. Рабочая база разработчика
/// в тестах не участвует и не может участвовать: строка подключения подменяется здесь.
/// </summary>
public sealed class ZettelApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16")
        .WithDatabase("zettel_tests")
        .Build();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        // Первый запрос поднимает хост: Program.cs накатывает миграции при старте,
        // поэтому схема появляется здесь же.
        using var _ = CreateClient();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    // `IAsyncLifetime` в xUnit v3 наследует `IAsyncDisposable`, поэтому отдельная реализация
    // не нужна: подходит переопределённый выше `DisposeAsync` фабрики.

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
        builder.UseEnvironment("Testing");
    }

    /// <summary>Прямой доступ к базе — чтобы проверять, что именно записалось.</summary>
    public async Task<T> QueryAsync<T>(Func<TournamentDbContext, Task<T>> query)
    {
        using var scope = Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<TournamentDbContext>());
    }

    /// <summary>Подготовка данных для теста — тем же путём, что и проверка.</summary>
    public async Task ExecuteAsync(Func<TournamentDbContext, Task> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TournamentDbContext>();
        await action(db);
        await db.SaveChangesAsync();
    }
}

[CollectionDefinition(nameof(ZettelApiCollection))]
public sealed class ZettelApiCollection : ICollectionFixture<ZettelApiFixture>;
