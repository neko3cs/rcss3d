using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rcss3d.Agent.Skill;

/// <summary>外部 JSON から読み込める（検証可能な）スキルパラメータ。</summary>
public interface ISkillParameters
{
    /// <summary>型固有の追加検証（範囲・相関）。既定では何もしない。違反時は <see cref="SkillParameterException"/> をスローする。</summary>
    /// <exception cref="SkillParameterException">範囲外・不整合な値があるとき。</exception>
    void Validate()
    {
    }
}

/// <summary>JSON 読み込み・検証に失敗したときの例外（<see cref="Exception.Message"/> にファイルと原因を含む）。</summary>
public sealed class SkillParameterException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 歩行・キック・起き上がりのパラメータを外部 JSON から読み込む（Python 側 CMA-ES との受け渡し用）。
/// キーは camelCase のプロパティ名で、既定値に対する部分上書きが可能（記載のないキーは既定値のまま）。
/// 未知のキー・数値以外・非有限値・範囲外の値はエラーにする。
/// </summary>
public static class SkillParameterFiles
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    /// <summary>パラメータを JSON 文字列にする（<c>--dump-default-params</c> と Python 側スキーマの基準）。</summary>
    public static string ToJson<T>(T parameters) where T : ISkillParameters =>
        JsonSerializer.Serialize(parameters, Options);

    /// <summary>JSON ファイルを読み、<paramref name="defaults"/> へ上書きしたパラメータを返す。</summary>
    /// <exception cref="SkillParameterException">ファイルがない・JSON が不正・未知キー・不正値。</exception>
    public static T Load<T>(string path, T defaults) where T : ISkillParameters
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SkillParameterException($"Cannot read parameter file '{path}': {ex.Message}", ex);
        }
        try
        {
            return Parse(text, defaults);
        }
        catch (SkillParameterException ex)
        {
            throw new SkillParameterException($"Invalid parameter file '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>JSON 文字列を読み、<paramref name="defaults"/> へ上書きしたパラメータを返す。</summary>
    /// <exception cref="SkillParameterException">JSON が不正・未知キー・不正値。</exception>
    public static T Parse<T>(string json, T defaults) where T : ISkillParameters
    {
        JsonObject overrides;
        try
        {
            overrides = JsonNode.Parse(json) as JsonObject
                ?? throw new SkillParameterException("The top-level JSON value must be an object.");
        }
        catch (JsonException ex)
        {
            throw new SkillParameterException($"Malformed JSON: {ex.Message}", ex);
        }

        var merged = (JsonObject)JsonSerializer.SerializeToNode(defaults, Options)!;
        foreach (var (key, value) in overrides)
        {
            if (!merged.ContainsKey(key))
            {
                throw new SkillParameterException($"Unknown parameter '{key}'.");
            }
            if (value is not JsonValue v || !v.TryGetValue<double>(out var number) || !double.IsFinite(number))
            {
                throw new SkillParameterException($"Parameter '{key}' must be a finite number.");
            }
            merged[key] = JsonValue.Create(number);
        }

        T result;
        try
        {
            result = merged.Deserialize<T>(Options)!;
        }
        catch (JsonException ex)
        {
            throw new SkillParameterException($"Invalid parameter value: {ex.Message}", ex);
        }
        Validate(result);
        return result;
    }

    /// <summary>値の妥当性（時間・ゲイン・倍率は正、角度は ±180° 以内、他は有限）を検証する。</summary>
    /// <exception cref="SkillParameterException">範囲外の値があるとき。</exception>
    public static void Validate(ISkillParameters parameters)
    {
        foreach (var property in parameters.GetType().GetProperties())
        {
            var raw = property.GetValue(parameters);
            if (raw is not (double or int))
            {
                continue;
            }
            var value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            var name = property.Name;
            var ok = name switch
            {
                _ when name.EndsWith("Time", StringComparison.Ordinal) => value > 0.0,
                "StepPeriod" or "StartupDuration" or "Gain" or "MotionTimeScale" or "CommandRampPerStep" => value > 0.0,
                _ when name.EndsWith("Deg", StringComparison.Ordinal) => Math.Abs(value) <= 180.0,
                "GaitRampSteps" => value >= 1.0,
                _ => double.IsFinite(value),
            };
            if (!ok)
            {
                throw new SkillParameterException($"Parameter '{char.ToLowerInvariant(name[0])}{name[1..]}' is out of range (got {value}).");
            }
        }
        parameters.Validate();
    }
}
