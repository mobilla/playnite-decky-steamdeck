using Playnite.SDK;
using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using System;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    public static class GameMapper
    {
        internal static string GetSortName(Game game) =>
            string.IsNullOrEmpty(game.SortingName) ? game.Name : game.SortingName!;

        public static GameDto ToDto(this Game game)
        {
            if (game == null) throw new ArgumentNullException(nameof(game));

            var dto = new GameDto
            {
                Id = game.Id.ToString(),
                Name = game.Name,
                SortName = GetSortName(game),
                Platforms = game.Platforms?.Select(p => p.Name).ToArray() ?? Array.Empty<string>(),
                Genres = game.Genres?.Select(g => g.Name).ToArray() ?? Array.Empty<string>(),
                Developers = game.Developers?.Select(d => d.Name).ToArray() ?? Array.Empty<string>(),
                Publishers = game.Publishers?.Select(p => p.Name).ToArray() ?? Array.Empty<string>(),
                ReleaseDate = game.ReleaseDate?.ToString(),
                Description = game.Description,
                CoverUrl = GetCoverUrl(game),
                InstallStatus = game.IsRunning ? "Running" : game.IsInstalled ? "Installed" : "None",
                InstallDirectory = game.InstallDirectory,
                StoreUrl = null,
                GameId = game.GameId?.ToString(),
                Tags = game.Tags?.Select(t => t.Name).ToArray() ?? Array.Empty<string>(),
                Favorite = game.Favorite,
                CompletionStatus = game.CompletionStatus?.Name,
                Playtime = (long)game.Playtime,
                LastPlayed = game.LastActivity?.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Added = game.Added?.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Rating = game.UserScore,
                CommunityScore = game.CommunityScore,
                CriticScore = game.CriticScore,
                Source = game.Source?.Name ?? string.Empty,
                IsCustom = false
            };

            dto.ReleaseYear = game.ReleaseDate?.Year;

            dto.Launchers = Array.Empty<LauncherDto>();

            return dto;
        }

        private static string? GetCoverUrl(Game game)
        {
            try
            {
                if (!string.IsNullOrEmpty(game.CoverImage))
                {
                    return game.CoverImage;
                }
            }
            catch
            {
                // Ignore cover retrieval errors
            }
            return null;
        }
    }
}
