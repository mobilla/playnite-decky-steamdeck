using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// Sorts like Playnite's library view, except that games without a value go last in both directions.
    /// </summary>
    public static class GameSorter
    {
        /// <summary>Sort orders offered to the Deck. Presets may use any Playnite sort order.</summary>
        public static readonly (SortOrder Order, string Label)[] Offered =
        {
            (SortOrder.Name, "Name"),
            (SortOrder.RecentActivity, "Recent activity"),
            (SortOrder.Added, "Date added"),
            (SortOrder.Playtime, "Time played"),
            (SortOrder.ReleaseDate, "Release date"),
            (SortOrder.UserScore, "User score"),
            (SortOrder.CriticScore, "Critic score"),
            (SortOrder.CommunityScore, "Community score"),
            (SortOrder.PlayCount, "Play count"),
            (SortOrder.InstallSize, "Install size"),
            (SortOrder.CompletionStatus, "Completion status")
        };

        // Playnite's view compares text with the invariant culture.
        private static readonly StringComparer TextComparer = StringComparer.InvariantCulture;
        private static readonly IComparer<object?> KeyComparer = Comparer<object?>.Create((a, b) =>
            a is string text ? TextComparer.Compare(text, b as string) : Comparer<object?>.Default.Compare(a, b));

        public static string GetSortName(Game game) =>
            (string.IsNullOrEmpty(game.SortingName) ? game.Name : game.SortingName) ?? string.Empty;

        public static bool TryParse(string value, out SortOrder order) =>
            Enum.TryParse(value, true, out order) && string.Equals(order.ToString(), value, StringComparison.OrdinalIgnoreCase);

        public static List<Game> Sort(IEnumerable<Game> games, SortOrder order, bool ascending, Func<Game, string?> libraryName)
        {
            var known = games.Select(game => (Game: game, Key: GetKey(game, order, libraryName))).OrderBy(item => item.Key == null);
            var sorted = ascending
                ? known.ThenBy(item => item.Key, KeyComparer)
                : known.ThenByDescending(item => item.Key, KeyComparer);
            return sorted
                .ThenBy(item => GetSortName(item.Game), TextComparer)
                .ThenBy(item => item.Game.Id)
                .Select(item => item.Game)
                .ToList();
        }

        private static object? GetKey(Game game, SortOrder order, Func<Game, string?> libraryName)
        {
            switch (order)
            {
                case SortOrder.Name: return GetSortName(game);
                case SortOrder.Platforms: return Join(game.Platforms);
                case SortOrder.Library: return Text(libraryName(game));
                case SortOrder.Categories: return Join(game.Categories);
                case SortOrder.LastActivity: return game.LastActivity;
                case SortOrder.Genres: return Join(game.Genres);
                case SortOrder.ReleaseDate: return game.ReleaseDate;
                case SortOrder.Developers: return Join(game.Developers);
                case SortOrder.Publishers: return Join(game.Publishers);
                case SortOrder.Tags: return Join(game.Tags);
                case SortOrder.Series: return Join(game.Series);
                case SortOrder.AgeRatings: return Join(game.AgeRatings);
                case SortOrder.Version: return Text(game.Version);
                case SortOrder.Regions: return Join(game.Regions);
                case SortOrder.Source: return Text(game.Source?.Name);
                case SortOrder.PlayCount: return game.PlayCount;
                case SortOrder.Playtime: return game.Playtime;
                case SortOrder.CompletionStatus: return Text(game.CompletionStatus?.Name);
                case SortOrder.UserScore: return game.UserScore;
                case SortOrder.CriticScore: return game.CriticScore;
                case SortOrder.CommunityScore: return game.CommunityScore;
                case SortOrder.Added: return game.Added;
                case SortOrder.Modified: return game.Modified;
                case SortOrder.IsInstalled: return game.IsInstalled;
                case SortOrder.Hidden: return game.Hidden;
                case SortOrder.Favorite: return game.Favorite;
                case SortOrder.InstallDirectory: return Text(game.InstallDirectory);
                case SortOrder.Features: return Join(game.Features);
                case SortOrder.InstallSize: return game.InstallSize;
                case SortOrder.RecentActivity: return game.RecentActivity;
                case SortOrder.RomList: return Text(string.Join(", ", game.Roms?.ToArray().Select(rom => rom.Path) ?? Enumerable.Empty<string>()));
                default: return GetSortName(game);
            }
        }

        private static string? Join(IEnumerable<DatabaseObject>? items) =>
            items == null ? null : Text(string.Join(", ", items.Select(item => item.Name)));

        private static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
