using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core
{
    /// <summary>
    /// Shared Newtonsoft.Json serialization wrapper for all BetterWorlds modules.
    /// Avoids Unity 6's broken JsonUtility (which silently drops List&lt;T&gt; of plugin [Serializable] classes)
    /// and safely serializes Unity value types (Vector2, Vector3, Color, Quaternion) without self-referencing loop errors.
    /// </summary>
    public static class BetterJson
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            NullValueHandling = NullValueHandling.Include,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            // Replace (not Auto): JSON arrays REPLACE a collection that a field initialiser / constructor pre-filled instead of
            // being appended to it. Auto is what doubled every Mountains range (audit C4).
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            Converters =
            {
                new Vector3Converter(),
                new Vector2Converter(),
                new ColorConverter(),
                new QuaternionConverter()
            }
        };

        private static readonly JsonSerializerSettings CompactSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.None,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            NullValueHandling = NullValueHandling.Include,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            Converters =
            {
                new Vector3Converter(),
                new Vector2Converter(),
                new ColorConverter(),
                new QuaternionConverter()
            }
        };

        public static string ToJson(object? obj, bool prettyPrint = true)
        {
            if (obj == null) return "{}";
            return JsonConvert.SerializeObject(obj, prettyPrint ? Settings : CompactSettings);
        }

        public static T? FromJson<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return default;
            return JsonConvert.DeserializeObject<T>(json, Settings);
        }

        /// <summary>
        /// Non-throwing parse for live-edited files: returns false (and a readable <paramref name="error"/>) for empty, malformed or
        /// <c>null</c> JSON, so callers can keep their last good config instead of silently resetting to defaults.
        /// </summary>
        public static bool TryDeserialize<T>(string? json, out T? value, out string? error) where T : class
        {
            value = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "empty file";
                return false;
            }
            try
            {
                value = JsonConvert.DeserializeObject<T>(json!, Settings);
                if (value == null)
                {
                    error = "JSON was null";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                value = null;
                error = ex.Message;
                return false;
            }
        }

        public static void PopulateObject(string json, object target)
        {
            if (string.IsNullOrWhiteSpace(json) || target == null) return;
            JsonConvert.PopulateObject(json, target, Settings);
        }

        private sealed class Vector3Converter : JsonConverter<Vector3>
        {
            public override void WriteJson(JsonWriter writer, Vector3 value, JsonSerializer serializer)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("x");
                writer.WriteValue(value.x);
                writer.WritePropertyName("y");
                writer.WriteValue(value.y);
                writer.WritePropertyName("z");
                writer.WriteValue(value.z);
                writer.WriteEndObject();
            }

            public override Vector3 ReadJson(JsonReader reader, Type objectType, Vector3 existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return Vector3.zero;
                if (reader.TokenType == JsonToken.StartObject)
                {
                    JObject obj = JObject.Load(reader);
                    float x = ReadFloat(obj, "x", "X", "wx");
                    float y = ReadFloat(obj, "y", "Y");
                    float z = ReadFloat(obj, "z", "Z", "wz");
                    // Support 2D {x, y} points exported by older web tools where y represented world Z
                    if (obj["z"] == null && obj["Z"] == null && obj["wz"] == null && (obj["x"] != null || obj["X"] != null) && (obj["y"] != null || obj["Y"] != null))
                    {
                        return new Vector3(x, 0f, y);
                    }
                    return new Vector3(x, y, z);
                }
                if (reader.TokenType == JsonToken.StartArray)
                {
                    // [x, y, z] or the 2D world form [x, z]; the array is consumed so the surrounding list stays in sync
                    JArray arr = JArray.Load(reader);
                    if (arr.Count >= 3) return new Vector3(ArrayFloat(arr, 0), ArrayFloat(arr, 1), ArrayFloat(arr, 2));
                    if (arr.Count == 2) return new Vector3(ArrayFloat(arr, 0), 0f, ArrayFloat(arr, 1));
                    return existingValue;
                }
                return existingValue;
            }
        }

        private sealed class Vector2Converter : JsonConverter<Vector2>
        {
            public override void WriteJson(JsonWriter writer, Vector2 value, JsonSerializer serializer)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("x");
                writer.WriteValue(value.x);
                writer.WritePropertyName("y");
                writer.WriteValue(value.y);
                writer.WriteEndObject();
            }

            public override Vector2 ReadJson(JsonReader reader, Type objectType, Vector2 existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return Vector2.zero;
                if (reader.TokenType == JsonToken.StartObject)
                {
                    JObject obj = JObject.Load(reader);
                    float x = ReadFloat(obj, "x", "X", "wx");
                    float y = ReadFloat(obj, "y", "Y", "wz", "z", "Z");     // world 2D points are written as {x, z}
                    return new Vector2(x, y);
                }
                if (reader.TokenType == JsonToken.StartArray)
                {
                    JArray arr = JArray.Load(reader);
                    if (arr.Count >= 2) return new Vector2(ArrayFloat(arr, 0), ArrayFloat(arr, 1));
                    return existingValue;
                }
                return existingValue;
            }
        }

        private sealed class ColorConverter : JsonConverter<Color>
        {
            public override void WriteJson(JsonWriter writer, Color value, JsonSerializer serializer)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("r");
                writer.WriteValue(value.r);
                writer.WritePropertyName("g");
                writer.WriteValue(value.g);
                writer.WritePropertyName("b");
                writer.WriteValue(value.b);
                writer.WritePropertyName("a");
                writer.WriteValue(value.a);
                writer.WriteEndObject();
            }

            public override Color ReadJson(JsonReader reader, Type objectType, Color existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return Color.black;
                if (reader.TokenType == JsonToken.StartObject)
                {
                    JObject obj = JObject.Load(reader);
                    float r = ReadFloat(obj, "r", "R");
                    float g = ReadFloat(obj, "g", "G");
                    float b = ReadFloat(obj, "b", "B");
                    float a = obj["a"] != null || obj["A"] != null ? ReadFloat(obj, "a", "A") : 1f;
                    return new Color(r, g, b, a);
                }
                return existingValue;
            }
        }

        private sealed class QuaternionConverter : JsonConverter<Quaternion>
        {
            public override void WriteJson(JsonWriter writer, Quaternion value, JsonSerializer serializer)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("x");
                writer.WriteValue(value.x);
                writer.WritePropertyName("y");
                writer.WriteValue(value.y);
                writer.WritePropertyName("z");
                writer.WriteValue(value.z);
                writer.WritePropertyName("w");
                writer.WriteValue(value.w);
                writer.WriteEndObject();
            }

            public override Quaternion ReadJson(JsonReader reader, Type objectType, Quaternion existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return Quaternion.identity;
                if (reader.TokenType == JsonToken.StartObject)
                {
                    JObject obj = JObject.Load(reader);
                    return new Quaternion(
                        ReadFloat(obj, "x", "X"),
                        ReadFloat(obj, "y", "Y"),
                        ReadFloat(obj, "z", "Z"),
                        obj["w"] != null || obj["W"] != null ? ReadFloat(obj, "w", "W") : 1f);
                }
                return existingValue;
            }
        }

        private static float ReadFloat(JObject obj, params string[] keys)
        {
            foreach (string key in keys)
            {
                if (obj.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out JToken? token) && token != null && token.Type != JTokenType.Null)
                {
                    return TokenToFloat(token);
                }
            }
            return 0f;
        }

        private static float ArrayFloat(JArray arr, int index) => index < arr.Count ? TokenToFloat(arr[index]) : 0f;

        /// <summary>Numbers and numeric strings; anything else (or NaN / Infinity) is 0 instead of failing the whole config.</summary>
        private static float TokenToFloat(JToken token)
        {
            double d = 0;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                d = token.Value<double>();
            }
            else if (token.Type == JTokenType.String)
            {
                double.TryParse(token.Value<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);
            }
            if (double.IsNaN(d) || double.IsInfinity(d)) return 0f;
            return (float)d;
        }
    }
}
