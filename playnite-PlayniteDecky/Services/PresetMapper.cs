using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    public static class PresetMapper
    {
        // A preset may leave its sorting unset.
        public static SortOrder GetSortOrder(FilterPreset? preset) => preset?.SortingOrder ?? SortOrder.Name;

        public static bool IsAscending(FilterPreset? preset) =>
            (preset?.SortingOrderDirection ?? SortOrderDirection.Ascending) == SortOrderDirection.Ascending;

        public static List<Game> GetGames(IPlayniteAPI api, FilterPreset preset)
        {
            var settings = preset.Settings ?? new FilterPresetSettings();
            // The setting only affects filters on the name.
            var useFuzzyNames = string.IsNullOrEmpty(settings.Name) || UsesFuzzyNames(api.Paths.ConfigurationPath);
            if (!settings.UseAndFilteringStyle) return api.Database.GetFilteredGames(settings, useFuzzyNames).ToList();

            // The SDK call always accepts any of the values, so the fields that hold a list are left to MatchesAll.
            var others = Serialization.GetClone(settings);
            others.Genre = others.Platform = others.Publisher = others.Developer = others.Category = null;
            others.Tag = others.Series = others.Region = others.AgeRating = others.Feature = null;
            return api.Database.GetFilteredGames(others, useFuzzyNames).Where(game => MatchesAll(game, settings)).ToList();
        }

        // The SDK does not expose this setting. It is on by default.
        internal static bool UsesFuzzyNames(string configurationPath)
        {
            try
            {
                // Playnite must still be able to save its settings meanwhile.
                using (var file = new FileStream(Path.Combine(configurationPath, "config.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new JsonTextReader(new StreamReader(file)))
                {
                    var value = JObject.Load(reader)["FuzzyMatchingInNameFilter"];
                    return value?.Type != JTokenType.Boolean || (bool)value;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                return true;
            }
        }

        // Playnite's "match all" covers the fields that hold a list. The others can only match one value.
        private static bool MatchesAll(Game game, FilterPresetSettings settings) =>
            HasAll(settings.Genre, game.GenreIds, () => game.Genres) &&
            HasAll(settings.Platform, game.PlatformIds, () => game.Platforms) &&
            HasAll(settings.Publisher, game.PublisherIds, () => game.Publishers) &&
            HasAll(settings.Developer, game.DeveloperIds, () => game.Developers) &&
            HasAll(settings.Category, game.CategoryIds, () => game.Categories) &&
            HasAll(settings.Tag, game.TagIds, () => game.Tags) &&
            HasAll(settings.Series, game.SeriesIds, () => game.Series) &&
            HasAll(settings.Region, game.RegionIds, () => game.Regions) &&
            HasAll(settings.AgeRating, game.AgeRatingIds, () => game.AgeRatings) &&
            HasAll(settings.Feature, game.FeatureIds, () => game.Features);

        private static bool HasAll(IdItemFilterItemProperties? filter, List<Guid>? ids, Func<IEnumerable<DatabaseObject>?> items)
        {
            if (filter?.Ids?.Count > 0)
            {
                // The empty ID is Playnite's "None" choice.
                return filter.Ids.All(id => id == Guid.Empty ? ids == null || ids.Count == 0 : ids?.Contains(id) == true);
            }
            if (string.IsNullOrEmpty(filter?.Text)) return true;
            var texts = filter!.Text.Contains(",")
                ? filter.Text.Split(',').Select(text => text.Trim()).Where(text => text.Length > 0)
                : new[] { filter.Text };
            var names = items()?.Select(item => item.Name).ToList();
            return names != null && texts.All(text => names.Any(name =>
                name == null || name.IndexOf(text, StringComparison.InvariantCultureIgnoreCase) >= 0));
        }

        public static PresetDto ToDto(IPlayniteAPI api, FilterPreset preset) => new PresetDto
        {
            Id = preset.Id.ToString(),
            Name = preset.Name,
            SortOrder = GetSortOrder(preset).ToString(),
            SortAscending = IsAscending(preset),
            Count = GetGames(api, preset).Count
        };
    }
}
