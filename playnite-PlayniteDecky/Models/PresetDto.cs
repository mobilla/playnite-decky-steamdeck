namespace PlayniteDeckyExtension.Models
{
    public class PresetDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SortOrder { get; set; } = string.Empty;
        public bool SortAscending { get; set; }
        public int Count { get; set; }
    }
}
