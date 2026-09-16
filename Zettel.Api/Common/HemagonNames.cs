using System.Text.RegularExpressions;

namespace Zettel.Api.Common;

/// <summary>
/// Разбор и нормализация имён из Hemagon (АР-18, спека §7.2–7.3). Чистые функции: их поведение —
/// то, что видит организатор в превью, поэтому они живут отдельно от контроллера.
/// </summary>
public static partial class HemagonNames
{
    /// <summary>
    /// Слаг Hemagon уходит в путь запроса к чужому сервису, поэтому принимается только явно
    /// разрешённый набор символов, а не «всё, что не сломает URL».
    /// </summary>
    public static bool IsValidSlug(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && slug.Length <= 100 && SlugPattern().IsMatch(slug);

    /// <summary>
    /// `user._id` Hemagon — ObjectId MongoDB: ровно 24 hex-символа (инвариант 59). Колонка
    /// `varchar(24)` стерпела бы любые 24 символа, поэтому формат проверяется здесь.
    /// </summary>
    public static bool IsValidHemagonId(string? id) =>
        !string.IsNullOrEmpty(id) && HemagonIdPattern().IsMatch(id);

    /// <summary>
    /// Эвристика для случая, когда профиль не дотянулся: Hemagon пишет `name` как «Имя Фамилия».
    /// Два слова — имя и фамилия; три — имя, отчество, фамилия; больше — первое слово имя,
    /// остаток фамилия. Одно слово — фамилии нет, и придумывать её нельзя: организатор допишет.
    /// </summary>
    public static (string? First, string? Middle, string? Last) Split(string? displayName)
    {
        var parts = (displayName ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return parts.Length switch
        {
            0 => (null, null, null),
            1 => (parts[0], null, null),
            2 => (parts[0], null, parts[1]),
            3 => (parts[0], parts[1], parts[2]),
            _ => (parts[0], null, string.Join(' ', parts[1..])),
        };
    }

    /// <summary>
    /// Нормализация для сравнения: регистр, ё → е, дефис → пробел, схлопывание пробелов.
    /// Дефис приравнен к пробелу намеренно: «Иванов-Петров» и «Иванов Петров» в заявках
    /// пишут вперемешку, и различать их — плодить ложные «нет совпадения».
    /// </summary>
    public static string Normalize(string? value) =>
        value is null
            ? string.Empty
            : WhitespacePattern()
                .Replace(value.ToLowerInvariant().Replace('ё', 'е').Replace('-', ' '), " ")
                .Trim();

    /// <summary>Ключ сравнения человека: фамилия плюс имя, отчество не участвует.</summary>
    public static string PersonKey(string? firstName, string? lastName) =>
        $"{Normalize(lastName)}|{Normalize(firstName)}";

    /// <summary>Клуб совпал явно. Пустой с любой стороны — не совпадение и не расхождение.</summary>
    public static bool ClubConfirms(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && Normalize(a) == Normalize(b);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[0-9a-f]{24}$")]
    private static partial Regex HemagonIdPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
