using System;

namespace PlayniteDeckyExtension.Models
{
    public class FilterFieldDto
    {
        public string Field { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string[] Operators { get; set; } = Array.Empty<string>();
        public string[]? Values { get; set; }
        /// <summary>For each value, how many games that are not hidden have it.</summary>
        public int[]? Counts { get; set; }
    }
}
