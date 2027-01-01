using Newtonsoft.Json;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>The program that the user picked as a game's real window, for games that a launcher gets in front of.</summary>
    internal class GameWindowChoices
    {
        private static readonly ILogger Logger = LogManager.GetLogger();
        private readonly string _file;
        private readonly Dictionary<Guid, string> _programs;

        public GameWindowChoices(string dataFolder)
        {
            _file = Path.Combine(dataFolder, "game-windows.json");
            _programs = Load();
        }

        public string? Get(Guid gameId)
        {
            lock (_programs) return _programs.TryGetValue(gameId, out var program) ? program : null;
        }

        /// <param name="program">Null to leave it to the extension again.</param>
        public void Set(Guid gameId, string? program)
        {
            lock (_programs)
            {
                var previous = Get(gameId);
                Replace(gameId, program);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file));
                    var temporary = _file + ".tmp";
                    File.WriteAllText(temporary, JsonConvert.SerializeObject(_programs));
                    if (File.Exists(_file)) File.Replace(temporary, _file, null);
                    else File.Move(temporary, _file);
                }
                catch
                {
                    Replace(gameId, previous);
                    throw;
                }
            }
        }

        private void Replace(Guid gameId, string? program)
        {
            if (program == null) _programs.Remove(gameId);
            else _programs[gameId] = program;
        }

        private Dictionary<Guid, string> Load()
        {
            try
            {
                if (File.Exists(_file))
                    return JsonConvert.DeserializeObject<Dictionary<Guid, string>>(File.ReadAllText(_file),
                        new JsonSerializerSettings { MaxDepth = 32 }) ?? new Dictionary<Guid, string>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                Logger.Error(ex, "Could not read the chosen game windows");
            }
            return new Dictionary<Guid, string>();
        }
    }
}
