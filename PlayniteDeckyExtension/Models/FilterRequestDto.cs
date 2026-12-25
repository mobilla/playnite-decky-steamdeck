using System.Collections.Generic;

namespace PlayniteDeckyExtension.Models
{
    public class FilterPresetDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SortOrder { get; set; } = string.Empty;
        public bool SortAscending { get; set; }
        public List<FilterConditionDto> Filters { get; set; } = new List<FilterConditionDto>();
    }

    public class FilterConditionDto
    {
        public string Field { get; set; } = string.Empty;
        public string Operator { get; set; } = string.Empty;
        public object? Value { get; set; }
        public object? Value2 { get; set; }
    }

    public class FilterRequestDto
    {
        public List<FilterConditionDto> Filters { get; set; } = new List<FilterConditionDto>();
        public string SortOrder { get; set; } = "name";
        public bool SortAscending { get; set; } = true;
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 100;
    }
}