using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    internal static class PlayActions
    {
        /// <summary>
        /// Lists what Playnite would offer for a game, in the order that its action index refers to
        /// (GamesEditor.GetPlayActions). Call it on the UI thread, as Playnite does with these plugin methods.
        /// </summary>
        public static PlayActionsDto Get(IPlayniteAPI api, Game game)
        {
            var names = GetPluginActions(api, game);
            var isExact = true;
            var usedAutomatic = false;
            // Playnite copies its whole list on each call.
            var definitions = new Lazy<IList<EmulatorDefinition>>(() => api.Emulation.Emulators);

            foreach (var action in game.GameActions?.ToArray().Where(a => a.IsPlayAction) ?? Enumerable.Empty<GameAction>())
            {
                if (action.Type != GameActionType.Emulator)
                {
                    names.Add(action.Name);
                    continue;
                }

                int count;
                if (action.EmulatorId == Guid.Empty)
                {
                    // Playnite offers every compatible emulator once, however many actions ask for it.
                    if (usedAutomatic) continue;
                    count = api.Database.Emulators.ToList().Sum(emulator => CountCompatibleProfiles(definitions, game, emulator));
                    usedAutomatic = count > 0;
                }
                else
                {
                    var emulator = api.Database.Emulators.Get(action.EmulatorId);
                    if (emulator == null) continue;
                    count = action.EmulatorProfileId == null
                        ? CountCompatibleProfiles(definitions, game, emulator)
                        : emulator.AllProfiles.Any(profile => profile.Id == action.EmulatorProfileId) ? 1 : 0;
                }

                count *= Math.Max(1, game.Roms?.Count ?? 0);
                // Playnite makes the names of these choices itself, so it asks for them too.
                if (count > 1) isExact = false;
                if (count > 0) names.Add(action.Name);
            }

            if (!isExact) return new PlayActionsDto { ChoiceOnPc = true };
            return new PlayActionsDto
            {
                Actions = names.Select((name, index) => new PlayActionDto
                {
                    Index = index,
                    Name = string.IsNullOrWhiteSpace(name) ? "Play" : name!
                }).ToArray()
            };
        }

        // The same rules as Playnite's GameExtensions.GetCompatibleProfiles.
        private static int CountCompatibleProfiles(Lazy<IList<EmulatorDefinition>> definitions, Game game, Emulator emulator)
        {
            var platformIds = game.PlatformIds;
            if (platformIds == null || platformIds.Count == 0) return 0;
            var specifications = game.Platforms?.Select(platform => platform.SpecificationId).Where(id => !string.IsNullOrEmpty(id)).ToList();
            var definition = string.IsNullOrEmpty(emulator.BuiltInConfigId)
                ? null
                : definitions.Value.FirstOrDefault(item => item.Id == emulator.BuiltInConfigId);

            var custom = emulator.CustomProfiles?.Count(profile => profile.Platforms?.Intersect(platformIds).Any() == true) ?? 0;
            var builtIn = emulator.BuiltinProfiles?.Count(profile => definition?.Profiles?
                .FirstOrDefault(item => item.Name == profile.BuiltInProfileName)?.Platforms?
                .Any(platform => specifications?.Contains(platform) == true) == true) ?? 0;
            return custom + builtIn;
        }

        private static List<string?> GetPluginActions(IPlayniteAPI api, Game game)
        {
            var names = new List<string?>();
            foreach (var plugin in api.Addons.Plugins)
            {
                if (!game.IncludeLibraryPluginAction && plugin.Id == game.PluginId) continue;
                try
                {
                    var controllers = plugin.GetPlayActions(new GetPlayActionsArgs { Game = game })?.ToList() ?? new List<PlayController>();
                    names.AddRange(controllers.Select(controller => controller.Name));
                    controllers.ForEach(controller => controller.Dispose());
                }
                catch (Exception ex)
                {
                    // Playnite leaves such a plugin out as well.
                    LogManager.GetLogger().Error(ex, $"Could not read the play actions of plugin {plugin.Id}");
                }
            }
            return names;
        }
    }
}
