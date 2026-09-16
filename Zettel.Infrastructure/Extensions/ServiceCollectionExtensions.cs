using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zettel.Domain.Files;
using Zettel.Domain.Integrations;
using Zettel.Infrastructure.Files;
using Zettel.Infrastructure.Format;
using Zettel.Infrastructure.Integrations;
using Zettel.Infrastructure.Persistence;

namespace Zettel.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddZettel(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<TournamentDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Postgres")));

        services.AddSingleton<ITournamentFormatParser, TournamentFormatParser>();

        //services.AddScoped<IFileStorage, PostgresFileStorage>();

        // Интеграция с Hemagon (АР-18). Все обращения к чужому сервису идут отсюда, а не из
        // браузера. Ретраев нет намеренно: накануне турнира честная ошибка полезнее подвисшей
        // вкладки. Адрес вынесен в конфигурацию, но дефолт зашит — без секции всё работает.
        services.AddMemoryCache();
        services.AddHttpClient<IHemagonClient, HemagonClient>(client =>
        {
            var baseAddress = configuration["Hemagon:BaseAddress"] ?? "https://hemagon.com/api/";
            client.BaseAddress = new Uri(baseAddress.EndsWith('/') ? baseAddress : baseAddress + "/");
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Zettel-TournamentManager/0.1");
        });

        return services;
    }
}
