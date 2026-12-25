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
        public string? CoverUrl { get; set; }
        public string InstallStatus { get; set; } = "None";
        public string? InstallDirectory { get; set; }
        public LauncherDto[] Launchers { get; set; } = Array.Empty<LauncherDto>();
        public string? StoreUrl { get; set; }
        public string? GameId { get; set; }
        public long? SizeOnDisk { get; set; }
        public string[] Tags { get; set; } = Array.Empty<string>();
        public string[] Categories { get; set; } = Array.Empty<string>();
        public bool Favorite { get; set; }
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

    public class LauncherDto
    {
        public string Name { get; set; } = string.Empty;
        public string Executable { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string WorkingDir { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
    }
}