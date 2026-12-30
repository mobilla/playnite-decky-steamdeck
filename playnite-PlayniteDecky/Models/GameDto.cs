using System;

namespace PlayniteDeckyExtension.Models
{
    public class GameDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SortName { get; set; } = string.Empty;
        public string[] Platforms { get; set; } = Array.Empty<string>();
        public string[] Genres { get; set; } = Array.Empty<string>();
        public string[] Developers { get; set; } = Array.Empty<string>();
        public string[] Publishers { get; set; } = Array.Empty<string>();
        public string? ReleaseDate { get; set; }
        public string? Description { get; set; }
        public string? CoverId { get; set; }
        public string? BackgroundId { get; set; }
        public string InstallStatus { get; set; } = "None";
        /// <summary>Only for a single game that is running. Needed to quit it.</summary>
        public string? RunId { get; set; }
        public string? InstallDirectory { get; set; }
        public string? StoreUrl { get; set; }
        public string? GameId { get; set; }
        public long? SizeOnDisk { get; set; }
        public string[] Tags { get; set; } = Array.Empty<string>();
        public string[] Categories { get; set; } = Array.Empty<string>();
        public bool Favorite { get; set; }
        public bool Hidden { get; set; }
        public string? CompletionStatus { get; set; }
        public long Playtime { get; set; }
        public string? LastPlayed { get; set; }
        public string? Added { get; set; }
        public int? Rating { get; set; }
        public int? CommunityScore { get; set; }
        public int? CriticScore { get; set; }
        public int? ReleaseYear { get; set; }
        public string Source { get; set; } = string.Empty;
        public bool IsCustom { get; set; }
    }
}
