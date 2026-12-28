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
        private static readonly HashSet<string> SupportedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "platforms", "genres", "installstatus", "favorite", "name", "source",
            "playtime", "releaseyear", "rating"
        };

        public static bool IsSupported(string field)
        {
            return SupportedFields.Contains(field);
        }

        public static IEnumerable<FilterFieldDto> GetFilterDefinitions(IGameDatabaseAPI db)
        {
            yield return new FilterFieldDto
            {
                Field = "name",
                Label = "Name",
                Type = "string",
                Operators = new[] { "contains", "eq", "neq", "startswith" }
            };

            yield return new FilterFieldDto
            {
                Field = "platforms",
                Label = "Platforms",
                Type = "enum",
                Operators = new[] { "any", "not_any", "eq" },
                Values = db.Platforms.Select(p => p.Name).OrderBy(n => n).ToArray()
            };

            yield return new FilterFieldDto
            {
                Field = "genres",
                Label = "Genres",
                Type = "enum",
                Operators = new[] { "any", "not_any", "eq" },
                Values = db.Genres.Select(g => g.Name).OrderBy(n => n).ToArray()
            };

            yield return new FilterFieldDto
            {
                Field = "source",
                Label = "Source",
                Type = "enum",
                Operators = new[] { "eq", "neq" },
                Values = db.Sources.Select(s => s.Name).OrderBy(n => n).ToArray()
            };

            yield return new FilterFieldDto
            {
                Field = "installStatus",
                Label = "Install Status",
                Type = "enum",
                Operators = new[] { "eq", "neq" },
                Values = new[] { "Installed", "None", "Running" }
            };

            yield return new FilterFieldDto
            {
                Field = "favorite",
                Label = "Favorite",
                Type = "bool",
                Operators = new[] { "eq" }
            };

            yield return new FilterFieldDto
            {
                Field = "playtime",
                Label = "Playtime (seconds)",
                Type = "number",
                Operators = new[] { "eq", "gt", "lt", "gte", "lte", "between" }
            };

            yield return new FilterFieldDto
            {
                Field = "releaseYear",
                Label = "Release Year",
                Type = "number",
                Operators = new[] { "eq", "gt", "lt", "gte", "lte", "between" }
            };

            yield return new FilterFieldDto
            {
                Field = "rating",
                Label = "User score (0–100)",
                Type = "number",
                Operators = new[] { "eq", "gt", "lt", "gte", "lte", "between" }
            };
        }

        public static IEnumerable<Game> ApplyFilters(IEnumerable<Game> games, FilterRequestDto request)
        {
            if (request.Filters == null || request.Filters.Count == 0)
            {
                return games;
            }

            foreach (var cond in request.Filters)
            {
                if (cond == null || !IsSupported(cond.Field) || string.IsNullOrEmpty(cond.Operator) || cond.Value == null)
                    throw new ArgumentException("Each filter needs a supported field, operator and value");
                ValidateValue(cond);
                games = games.Where(game => Matches(game, cond));
            }

            return games;
        }

        private static void ValidateValue(FilterConditionDto condition)
        {
            switch (condition.Field.ToLowerInvariant())
            {
                case "favorite":
                    if (!bool.TryParse(condition.Value?.ToString(), out _))
                        throw new ArgumentException("Favorite requires true or false");
                    break;
                case "playtime":
                case "releaseyear":
                case "rating":
                    var lower = ReadNumber(condition.Value);
                    if (condition.Operator.Equals("between", StringComparison.OrdinalIgnoreCase) && ReadNumber(condition.Value2) < lower)
                        throw new ArgumentException("The upper bound must be at least the lower bound");
                    break;
            }
        }

        private static bool Matches(Game game, FilterConditionDto condition)
        {
            var value = condition.Value?.ToString() ?? string.Empty;
            switch (condition.Field.ToLowerInvariant())
            {
                case "name":
                    return MatchString(game.Name, condition.Operator, value);
                case "platforms":
                    return MatchCollection(game.Platforms?.Select(item => item.Name), condition.Operator, value);
                case "genres":
                    return MatchCollection(game.Genres?.Select(item => item.Name), condition.Operator, value);
                case "source":
                    return MatchString(game.Source?.Name, condition.Operator, value);
                case "installstatus":
                    return MatchString(game.IsRunning ? "Running" : game.IsInstalled ? "Installed" : "None", condition.Operator, value);
                case "favorite":
                    return game.Favorite == Convert.ToBoolean(condition.Value ?? false);
                case "playtime":
                    return MatchNumber(game.Playtime, condition);
                case "releaseyear":
                    return game.ReleaseDate.HasValue && MatchNumber(game.ReleaseDate.Value.Year, condition);
                case "rating":
                    return game.UserScore.HasValue && MatchNumber(game.UserScore.Value, condition);
                default:
                    return true;
            }
        }

        private static bool MatchString(string? actual, string operation, string expected)
        {
            actual = actual ?? string.Empty;
            switch (operation.ToLowerInvariant())
            {
                case "contains":
                    return actual.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0;
                case "eq":
                    return actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
                case "neq":
                    return !actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
                case "startswith":
                    return actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
                default:
                    return false;
            }
        }

        private static bool MatchCollection(IEnumerable<string>? values, string operation, string expected)
        {
            var matches = values?.Any(name => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase)) == true;
            switch (operation.ToLowerInvariant())
            {
                case "not_any": return !matches;
                case "any":
                case "eq": return matches;
                default: return false;
            }
        }

        private static bool MatchNumber(double actual, FilterConditionDto condition)
        {
            var expected = ReadNumber(condition.Value);
            switch (condition.Operator.ToLowerInvariant())
            {
                case "eq": return actual == expected;
                case "gt": return actual > expected;
                case "lt": return actual < expected;
                case "gte": return actual >= expected;
                case "lte": return actual <= expected;
                case "between":
                    return actual >= expected && actual <= ReadNumber(condition.Value2);
                default: return false;
            }
        }

        private static double ReadNumber(object? value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                !double.IsNaN(number) && !double.IsInfinity(number))
            {
                return number;
            }
            throw new ArgumentException("Numeric filters require a finite number");
        }
    }
}
