using Zettel.Api.Common;
using Xunit;

namespace Zettel.Tests;

/// <summary>
/// Чистые функции разбора имён из Hemagon (АР-18, спека §7.2–7.3). То, что они возвращают,
/// организатор видит в превью и получает в базе — поэтому проверяются отдельно от эндпоинтов.
/// </summary>
public class HemagonNamesTests
{
    [Theory]
    [InlineData("winterhemacup-2025", true)]
    [InlineData("nomination-3kq0i", true)]
    [InlineData("level-one-reznoy-2026", true)]
    [InlineData("../users/admin", false)]
    [InlineData("a/b", false)]
    [InlineData("-leading-dash", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Slug_принимается_только_из_разрешённых_символов(string? slug, bool expected) =>
        Assert.Equal(expected, HemagonNames.IsValidSlug(slug));

    [Fact]
    public void Slug_длиннее_ста_символов_отвергается() =>
        Assert.False(HemagonNames.IsValidSlug(new string('a', 101)));

    [Theory]
    [InlineData("63ef726cee7ae206d2b8ecd2", true)]
    [InlineData("63EF726CEE7AE206D2B8ECD2", false)] // ObjectId приходит в нижнем регистре
    [InlineData("63ef726cee7ae206d2b8ecd", false)]  // 23 символа
    [InlineData("63ef726cee7ae206d2b8ecd22", false)] // 25
    [InlineData("zzef726cee7ae206d2b8ecd2", false)] // не hex
    [InlineData(null, false)]
    public void HemagonId_это_ровно_24_hex(string? id, bool expected) =>
        Assert.Equal(expected, HemagonNames.IsValidHemagonId(id));

    [Theory]
    // Hemagon пишет `name` как «Имя Фамилия» — проверено на живых данных.
    [InlineData("Виктор Пыжов", "Виктор", null, "Пыжов")]
    [InlineData("Alexandr Komarov", "Alexandr", null, "Komarov")]
    [InlineData("Иван Иванович Иванов", "Иван", "Иванович", "Иванов")]
    [InlineData("Анна ван дер Берг", "Анна", null, "ван дер Берг")]
    [InlineData("Черчилль", "Черчилль", null, null)]
    [InlineData("", null, null, null)]
    public void Split_разбирает_строку_имени(string input, string? first, string? middle, string? last)
    {
        var (f, m, l) = HemagonNames.Split(input);
        Assert.Equal(first, f);
        Assert.Equal(middle, m);
        Assert.Equal(last, l);
    }

    [Fact]
    public void Split_из_одного_слова_не_придумывает_фамилию()
    {
        var (_, _, last) = HemagonNames.Split("Черчилль");
        Assert.Null(last);
    }

    [Theory]
    [InlineData("Пётр", "петр")]
    [InlineData("  ИВАНОВ--ПЕТРОВ  ", "иванов петров")]
    [InlineData("Иванов Петров", "иванов петров")]
    [InlineData(null, "")]
    public void Normalize_снимает_регистр_ё_дефисы_и_лишние_пробелы(string? input, string expected) =>
        Assert.Equal(expected, HemagonNames.Normalize(input));

    [Fact]
    public void Дефис_и_пробел_в_фамилии_считаются_одним_и_тем_же() =>
        Assert.Equal(
            HemagonNames.PersonKey("Анна", "Иванова-Петрова"),
            HemagonNames.PersonKey("Анна", "Иванова Петрова"));

    [Fact]
    public void PersonKey_различает_разных_людей() =>
        Assert.NotEqual(
            HemagonNames.PersonKey("Иван", "Петров"),
            HemagonNames.PersonKey("Пётр", "Иванов"));

    [Theory]
    [InlineData("Чёрный лев", "Черный лев", true)]
    [InlineData("Ferox", "ferox", true)]
    [InlineData("Ferox", "Ravenblade", false)]
    // Пустой клуб — не совпадение и не расхождение: подтверждать им нечего.
    [InlineData(null, "Ferox", false)]
    [InlineData("Ferox", null, false)]
    [InlineData(null, null, false)]
    public void ClubConfirms_подтверждает_только_явное_совпадение(string? a, string? b, bool expected) =>
        Assert.Equal(expected, HemagonNames.ClubConfirms(a, b));
}
