using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    public static class FilterMapper
    {
        private static readonly string[] TextOperators = { "contains", "eq", "neq", "startswith" };
        private static readonly string[] ManyOperators = { "any", "all", "not_any" };
        private static readonly string[] OneOperators = { "eq", "neq" };
        private static readonly string[] BoolOperators = { "eq" };
        private static readonly string[] NumberOperators = { "eq", "gt", "lt", "gte", "lte", "between" };

        public static IEnumerable<FilterFieldDto> GetFilterDefinitions(IGameDatabaseAPI db)
        {
            var games = db.Games.Where(game => !game.Hidden).ToList();
            yield return Field("name", "Name", "string", TextOperators);
            yield return Choices("platforms", "Platforms", ManyOperators, games, Names(game => game.Platforms));
            yield return Choices("genres", "Genres", ManyOperators, games, Names(game => game.Genres));
            yield return Choices("tags", "Tags", ManyOperators, games, Names(game => game.Tags));
            yield return Choices("categories", "Categories", ManyOperators, games, Names(game => game.Categories));
            yield return Choices("features", "Features", ManyOperators, games, Names(game => game.Features));
            yield return Choices("series", "Series", ManyOperators, games, Names(game => game.Series));
            yield return Choices("developers", "Developers", ManyOperators, games, Names(game => game.Developers));
            yield return Choices("publishers", "Publishers", ManyOperators, games, Names(game => game.Publishers));
            yield return Choices("source", "Source", OneOperators, games, game => new[] { game.Source?.Name });
            yield return Choices("completionStatus", "Completion Status", OneOperators, games, game => new[] { game.CompletionStatus?.Name });
            yield return Field("installStatus", "Install Status", "enum", OneOperators, new[] { "Installed", "None", "Running" });
            yield return Field("favorite", "Favorite", "bool", BoolOperators);
            yield return Field("hidden", "Hidden", "bool", BoolOperators);
            yield return Field("playtime", "Playtime (seconds)", "number", NumberOperators);
            yield return Field("releaseYear", "Release Year", "number", NumberOperators);
            yield return Field("rating", "User score (0–100)", "number", NumberOperators);
        }

        private static FilterFieldDto Field(string field, string label, string type, string[] operators, string[]? values = null) =>
            new FilterFieldDto { Field = field, Label = label, Type = type, Operators = operators, Values = values };

        /// <summary>Values that no game has are left out: choosing one could only give an empty list.</summary>
        private static FilterFieldDto Choices(
            string field, string label, string[] operators, List<Game> games, Func<Game, IEnumerable<string?>> values)
        {
            var counts = games
                .SelectMany(game => values(game).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.OrdinalIgnoreCase))
                .GroupBy(name => name!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var choices = Field(field, label, "enum", operators, counts.Select(group => group.Key).ToArray());
            choices.Counts = counts.Select(group => group.Count()).ToArray();
            return choices;
        }

        private static Func<Game, IEnumerable<string?>> Names(Func<Game, IEnumerable<DatabaseObject>?> items) =>
            game => items(game)?.Select(item => item.Name) ?? Enumerable.Empty<string>();

        public static bool HasField(FilterRequestDto? request, string field) =>
            request?.Filters?.Any(cond => string.Equals(cond?.Field, field, StringComparison.OrdinalIgnoreCase)) == true;

        public static IEnumerable<Game> ApplyFilters(IEnumerable<Game> games, FilterRequestDto request)
        {
            if (request.Filters == null) return games;
            var conditions = request.Filters.Select(Compile).ToList();
            return games.Where(game => conditions.All(matches => matches(game)));
        }

        private static Func<Game, bool> Compile(FilterConditionDto? condition)
        {
            if (condition == null || string.IsNullOrEmpty(condition.Field) || string.IsNullOrEmpty(condition.Operator) || condition.Value == null)
                throw new ArgumentException("Each filter needs a supported field, operator and value");

            switch (condition.Field.ToLowerInvariant())
            {
                case "name": return MatchText(condition, game => game.Name);
                case "platforms": return MatchNames(condition, game => game.Platforms);
                case "genres": return MatchNames(condition, game => game.Genres);
                case "tags": return MatchNames(condition, game => game.Tags);
                case "categories": return MatchNames(condition, game => game.Categories);
                case "features": return MatchNames(condition, game => game.Features);
                case "series": return MatchNames(condition, game => game.Series);
                case "developers": return MatchNames(condition, game => game.Developers);
                case "publishers": return MatchNames(condition, game => game.Publishers);
                case "source": return MatchValues(condition, game => new[] { game.Source?.Name });
                case "completionstatus": return MatchValues(condition, game => new[] { game.CompletionStatus?.Name });
                case "installstatus": return MatchValues(condition, InstallStates);
                case "favorite": return MatchBool(condition, game => game.Favorite);
                case "hidden": return MatchBool(condition, game => game.Hidden);
                case "playtime": return MatchNumber(condition, game => game.Playtime);
                case "releaseyear": return MatchNumber(condition, game => game.ReleaseDate?.Year);
                case "rating": return MatchNumber(condition, game => game.UserScore);
                default: throw new ArgumentException($"Unknown filter field: {condition.Field}");
            }
        }

        private static string[] InstallStates(Game game) =>
            game.IsRunning ? new[] { "Running", "Installed" } : new[] { game.IsInstalled ? "Installed" : "None" };

        private static Func<Game, bool> MatchText(FilterConditionDto condition, Func<Game, string?> actual)
        {
            var expected = Text(condition.Value);
            switch (condition.Operator.ToLowerInvariant())
            {
                case "contains": return game => (actual(game) ?? string.Empty).IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0;
                case "startswith": return game => (actual(game) ?? string.Empty).StartsWith(expected, StringComparison.OrdinalIgnoreCase);
                case "eq": return game => string.Equals(actual(game) ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
                case "neq": return game => !string.Equals(actual(game) ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
                default: throw UnknownOperator(condition);
            }
        }

        private static Func<Game, bool> MatchNames(FilterConditionDto condition, Func<Game, IEnumerable<DatabaseObject>?> items) =>
            MatchValues(condition, Names(items));

        private static Func<Game, bool> MatchValues(FilterConditionDto condition, Func<Game, IEnumerable<string?>> actual)
        {
            var values = condition.Value is JArray list ? list.Select(Text) : new[] { Text(condition.Value) };
            var expected = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
            if (expected.Count == 0) throw new ArgumentException($"The {condition.Field} filter needs at least one value");

            switch (condition.Operator.ToLowerInvariant())
            {
                case "any":
                case "eq":
                    return game => actual(game).Any(name => expected.Contains(name ?? string.Empty));
                case "not_any":
                case "neq":
                    return game => !actual(game).Any(name => expected.Contains(name ?? string.Empty));
                case "all":
                    return game => expected.IsSubsetOf(actual(game).Select(name => name ?? string.Empty));
                default:
                    throw UnknownOperator(condition);
            }
        }

        private static Func<Game, bool> MatchBool(FilterConditionDto condition, Func<Game, bool> actual)
        {
            if (!condition.Operator.Equals("eq", StringComparison.OrdinalIgnoreCase)) throw UnknownOperator(condition);
            if (!bool.TryParse(Text(condition.Value), out var expected))
                throw new ArgumentException($"The {condition.Field} filter requires true or false");
            return game => actual(game) == expected;
        }

        // A game without the number never matches.
        private static Func<Game, bool> MatchNumber(FilterConditionDto condition, Func<Game, double?> actual)
        {
            var expected = ReadNumber(condition.Value);
            switch (condition.Operator.ToLowerInvariant())
            {
                case "eq": return game => actual(game) == expected;
                case "gt": return game => actual(game) > expected;
                case "lt": return game => actual(game) < expected;
                case "gte": return game => actual(game) >= expected;
                case "lte": return game => actual(game) <= expected;
                case "between":
                    var upper = ReadNumber(condition.Value2);
                    if (upper < expected) throw new ArgumentException("The upper bound must be at least the lower bound");
                    return game => actual(game) >= expected && actual(game) <= upper;
                default: throw UnknownOperator(condition);
            }
        }

        private static ArgumentException UnknownOperator(FilterConditionDto condition) =>
            new ArgumentException($"The {condition.Field} filter does not support {condition.Operator}");

        private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        private static double ReadNumber(object? value)
        {
            if (double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                !double.IsNaN(number) && !double.IsInfinity(number))
            {
                return number;
            }
            throw new ArgumentException("Numeric filters require a finite number");
        }
    }
}
