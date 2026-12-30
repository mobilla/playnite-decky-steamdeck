using System.Collections.Generic;

namespace PlayniteDeckyExtension.Models
{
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
    }
}
