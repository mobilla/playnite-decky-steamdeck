using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace PlayniteDeckyExtension.Services
{
    public static class GameMapper
    {
        public static GameDto ToDto(Game game, bool withDescription)
        {
            return new GameDto
            {
                Id = game.Id.ToString(),
                Name = game.Name,
                SortName = GameSorter.GetSortName(game),
                Platforms = Names(game.Platforms),
                Genres = Names(game.Genres),
                Developers = Names(game.Developers),
                Publishers = Names(game.Publishers),
                ReleaseDate = game.ReleaseDate?.ToString(),
                ReleaseYear = game.ReleaseDate?.Year,
                Description = withDescription ? ToPlainText(game.Description) : null,
                CoverId = GetImageId(game.CoverImage),
                BackgroundId = GetImageId(game.BackgroundImage),
                InstallStatus = game.IsRunning ? "Running" : game.IsInstalled ? "Installed" : game.IsInstalling ? "Installing" : "None",
                InstallDirectory = game.InstallDirectory,
                GameId = game.GameId,
                Tags = Names(game.Tags),
                Categories = Names(game.Categories),
                Favorite = game.Favorite,
                Hidden = game.Hidden,
                CompletionStatus = game.CompletionStatus?.Name,
                Playtime = (long)game.Playtime,
                LastPlayed = ToUtc(game.LastActivity),
                Added = ToUtc(game.Added),
                Rating = game.UserScore,
                CommunityScore = game.CommunityScore,
                CriticScore = game.CriticScore,
                Source = game.Source?.Name ?? string.Empty
            };
        }

        private static string[] Names(IEnumerable<DatabaseObject>? items) =>
            items?.Select(item => item.Name).ToArray() ?? Array.Empty<string>();

        private static string? ToUtc(DateTime? value) => value?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");

        /// <summary>Playnite stores each new image under a new file name. Web images have no local file, so they get no ID.</summary>
        public static string? GetImageId(string? image)
        {
            if (string.IsNullOrEmpty(image) || image!.IndexOf("://", StringComparison.Ordinal) >= 0) return null;
            var name = image.Substring(image.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            var dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        /// <summary>Turns Playnite's HTML descriptions into text, with paragraphs kept as blank lines.</summary>
        public static string? ToPlainText(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            var text = html!.Replace("\r\n", "\n");
            if (Regex.IsMatch(text, @"</?[a-z][^>]*>", RegexOptions.IgnoreCase))
            {
                text = Regex.Replace(text, @"<!--.*?-->|<(script|style)\b.*?</\1\s*>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
                text = Regex.Replace(text, @"\s+", " ");
                text = Regex.Replace(text, @"<br\b[^>]*>|</(li|tr)\s*>", "\n", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"<li\b[^>]*>", "\n• ", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"</?(p|div|h[1-6]|ul|ol|table|blockquote|section|hr)\b[^>]*>", "\n\n", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"</?[a-z][^>]*>", string.Empty, RegexOptions.IgnoreCase);
            }

            text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
            text = Regex.Replace(text, @"[ \t]*\n[ \t]*", "\n");
            text = Regex.Replace(text, @"[ \t]{2,}", " ");
            text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
            // List items are separated by one line, not by a paragraph.
            text = Regex.Replace(text, @"(?<=\n• [^\n]*)\n\n(?=• )", "\n");
            return text.Length == 0 ? null : text;
        }
    }
}
