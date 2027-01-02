using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO;

namespace PlayniteDeckyExtension.Services
{
    internal static class JsonInput
    {
        private const int MaxDepth = 32;

        internal static JsonTextReader Open(TextReader input) => new JsonTextReader(input) { MaxDepth = MaxDepth };

        internal static JObject ReadObject(string json, DateParseHandling dates = DateParseHandling.DateTime) => Deserialize<JObject>(json, dates)
            ?? throw new JsonSerializationException("Expected a JSON object.");

        internal static T? Deserialize<T>(string json, DateParseHandling dates = DateParseHandling.DateTime) where T : class =>
            JsonConvert.DeserializeObject<T>(json, new JsonSerializerSettings
            {
                CheckAdditionalContent = true,
                MaxDepth = MaxDepth,
                DateParseHandling = dates
            });
    }
}
