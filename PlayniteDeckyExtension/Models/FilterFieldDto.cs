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
    }

    public class FilterOperator
    {
        public string Id { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
    }
}