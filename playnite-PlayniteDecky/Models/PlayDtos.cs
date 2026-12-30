using PlayniteDeckyExtension.Services;
using System;

namespace PlayniteDeckyExtension.Models
{
    public class PlayActionDto
    {
        public int Index { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class PlayActionsDto
    {
        public PlayActionDto[] Actions { get; set; } = Array.Empty<PlayActionDto>();
        public bool ChoiceOnPc { get; set; }
    }

    public class MonitorDto
    {
        public string Name { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int Width { get; set; }
        public int Height { get; set; }
        public bool IsPrimary { get; set; }
    }

    public class GameWindowDto
    {
        public string Program { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
    }

    public class GameWindowsDto
    {
        /// <summary>The program that the user picked, or null if the extension finds the window itself.</summary>
        public string? Chosen { get; set; }
        public bool IsRunning { get; set; }
        public GameWindowDto[] Windows { get; set; } = Array.Empty<GameWindowDto>();
    }

    public class SessionDto
    {
        public string? SessionId { get; set; }
        public string? RequestId { get; set; }
        public string? GameId { get; set; }
        public string? GameName { get; set; }
        public string State { get; set; } = string.Empty;
        public string? RunId { get; set; }
        public MonitorDto? Monitor { get; set; }
        public string? MonitorMatch { get; set; }
        public string? Message { get; set; }
        public string StreamApp { get; set; } = string.Empty;
        /// <summary>The resolution and refresh rate that the Deck asked for.</summary>
        public DisplaySize? Display { get; set; }
        /// <summary>One of <see cref="ScreenChoice"/>, as the Deck asked for it.</summary>
        public string? ScreenMode { get; set; }
    }
}
