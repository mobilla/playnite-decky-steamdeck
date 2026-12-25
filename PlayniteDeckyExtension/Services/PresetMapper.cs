using Playnite.SDK;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    public static class PresetMapper
    {
        public static IEnumerable<FilterPresetDto> ToDtos(IGameDatabaseAPI db)
        {
            var presets = db.FilterPresets;
            if (presets == null) yield break;

            foreach (var preset in presets)
            {
                if (preset == null) continue;

                var dto = new FilterPresetDto
                {
                    Id = preset.Id.ToString(),
                    Name = preset.Name,
                    SortOrder = preset.SortingOrder.ToString(),
                    SortAscending = preset.SortingOrderDirection.ToString().Equals("Ascending", StringComparison.OrdinalIgnoreCase)
                };

                yield return dto;
            }
        }

    }
}