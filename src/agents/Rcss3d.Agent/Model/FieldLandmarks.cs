using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>フィールド寸法と固定ランドマーク座標（仕様 §1.6、FCP <c>World_Parser.py</c> の <c>LEFT_SIDE_FLAGS</c>）。</summary>
public static class FieldLandmarks
{
    /// <summary>フィールド長（m）。</summary>
    public const double FieldLength = 30.0;

    /// <summary>フィールド幅（m）。</summary>
    public const double FieldWidth = 20.0;

    /// <summary>ゴール幅（m）。</summary>
    public const double GoalWidth = 2.1;

    /// <summary>ゴール高さ（m）。ゴールポストの観測点は上端。</summary>
    public const double GoalHeight = 0.8;

    /// <summary>左チーム視点（= サーバー絶対座標）のランドマーク座標（m）。</summary>
    public static readonly IReadOnlyDictionary<string, Vector3> LeftSide = new Dictionary<string, Vector3>
    {
        ["F1L"] = new(-15f, 10f, 0f),
        ["F2L"] = new(-15f, -10f, 0f),
        ["F1R"] = new(15f, 10f, 0f),
        ["F2R"] = new(15f, -10f, 0f),
        ["G1L"] = new(-15f, 1.05f, 0.8f),
        ["G2L"] = new(-15f, -1.05f, 0.8f),
        ["G1R"] = new(15f, 1.05f, 0.8f),
        ["G2R"] = new(15f, -1.05f, 0.8f),
    };

    /// <summary>
    /// 自チーム基準（自陣ゴールが −x）のランドマーク座標を返す。右チームは (x, y) → (−x, −y) に反転する。
    /// 未知の名前やサイド未確定なら <c>null</c>。
    /// </summary>
    public static Vector3? Position(string name, TeamSide side)
    {
        if (side == TeamSide.Unknown || !LeftSide.TryGetValue(name, out var p))
        {
            return null;
        }
        return side == TeamSide.Right ? new Vector3(-p.X, -p.Y, p.Z) : p;
    }
}
