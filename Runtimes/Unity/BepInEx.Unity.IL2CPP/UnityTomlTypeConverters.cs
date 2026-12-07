using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;

namespace BepInEx.Unity.IL2CPP;

internal static class UnityTomlTypeConverters
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AddUnityEngineConverters()
    {
        // A config file saves on whatever thread sets a value, so these must not call into il2cpp like ColorUtility does
        TomlTypeConverter.AddConverter(typeof(Color), new TypeConverter
        {
            ConvertToString = (obj, type) => ToHtmlStringRGBA((Color) obj),
            ConvertToObject = (str, type) => ParseHtmlColor(str)
        });

        AddFloatsConverter(typeof(Vector2), ["x", "y"],
                           obj =>
                           {
                               var v = (Vector2) obj;
                               return [v.x, v.y];
                           },
                           f => new Vector2 { x = f[0], y = f[1] });
        AddFloatsConverter(typeof(Vector3), ["x", "y", "z"],
                           obj =>
                           {
                               var v = (Vector3) obj;
                               return [v.x, v.y, v.z];
                           },
                           f => new Vector3 { x = f[0], y = f[1], z = f[2] });
        AddFloatsConverter(typeof(Vector4), ["x", "y", "z", "w"],
                           obj =>
                           {
                               var v = (Vector4) obj;
                               return [v.x, v.y, v.z, v.w];
                           },
                           f => new Vector4 { x = f[0], y = f[1], z = f[2], w = f[3] });
        AddFloatsConverter(typeof(Quaternion), ["x", "y", "z", "w"],
                           obj =>
                           {
                               var q = (Quaternion) obj;
                               return [q.x, q.y, q.z, q.w];
                           },
                           f => new Quaternion { x = f[0], y = f[1], z = f[2], w = f[3] });
        AddFloatsConverter(typeof(Rect), ["x", "y", "width", "height"],
                           obj =>
                           {
                               var r = (Rect) obj;
                               return [r.m_XMin, r.m_YMin, r.m_Width, r.m_Height];
                           },
                           f => new Rect { m_XMin = f[0], m_YMin = f[1], m_Width = f[2], m_Height = f[3] });
    }

    private static void AddFloatsConverter(Type type,
                                           string[] fields,
                                           Func<object, float[]> toFloats,
                                           Func<float[], object> fromFloats)
    {
        TomlTypeConverter.AddConverter(type, new TypeConverter
        {
            ConvertToString = (obj, _) => ToJson(fields, toFloats(obj)),
            ConvertToObject = (str, _) => fromFloats(ParseJson(str, fields))
        });
    }

    private static string ToJson(string[] fields, float[] values) =>
        "{" + string.Join(",", fields.Select((field, i) => $"\"{field}\":{values[i].ToString(CultureInfo.InvariantCulture)}")) + "}";

    private static float[] ParseJson(string str, string[] fields)
    {
        var json = str.Trim();
        if (!json.StartsWith('{') || !json.EndsWith('}'))
            throw new FormatException($"Invalid value, expected {ToJson(fields, new float[fields.Length])}");

        var values = new float[fields.Length];
        foreach (var part in json.Trim('{', '}').Split(','))
        {
            var pair = part.Split(':');
            var index = pair.Length == 2 ? Array.IndexOf(fields, pair[0].Trim(' ', '"')) : -1;
            if (index >= 0 && float.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                values[index] = value;
        }

        return values;
    }

    private static string ToHtmlStringRGBA(Color color) =>
        $"{ToByte(color.r):X2}{ToByte(color.g):X2}{ToByte(color.b):X2}{ToByte(color.a):X2}";

    private static int ToByte(float channel) => Math.Clamp((int) Math.Round(channel * 255f), 0, 255);

    private static Color ParseHtmlColor(string str)
    {
        var hex = str.Trim('#', ' ');
        if (hex.Length is not (3 or 4 or 6 or 8) ||
            !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
            throw new FormatException("Invalid color string, expected hex #RRGGBBAA");

        // #RGB and #RGBA repeat each digit, so F0A reads as FF00AA
        if (hex.Length <= 4)
            hex = string.Concat(hex.Select(digit => new string(digit, 2)));
        if (hex.Length == 6)
            hex += "FF";

        var value = uint.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return new Color
        {
            r = ((value >> 24) & 0xFF) / 255f,
            g = ((value >> 16) & 0xFF) / 255f,
            b = ((value >> 8) & 0xFF) / 255f,
            a = (value & 0xFF) / 255f
        };
    }
}
