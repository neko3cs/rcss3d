using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 視覚で観測した他選手（味方・相手）の推定状態。経路計画（F-16）の障害物として使う。
/// 位置は見えた部位の代表点（<c>head</c> 優先、無ければ見えた部位の平均）を自チーム基準のフィールド座標へ変換したもの。
/// </summary>
/// <param name="Team">チーム名（欠落時は <c>null</c>）。</param>
/// <param name="Id">背番号（欠落時は <c>null</c>）。</param>
/// <param name="FieldPosition">代表点の自チーム基準フィールド座標（m）。</param>
/// <param name="LastSeenTime">最終観測時のサーバー時刻（s）。</param>
/// <param name="IsTeammate">自チームの選手か（自チーム名が未設定なら常に <c>false</c>）。</param>
public sealed record PlayerState(string? Team, int? Id, Vector3 FieldPosition, double LastSeenTime, bool IsTeammate)
{
    /// <summary>水平面上の位置（m）。</summary>
    public Vector2 Position2D => new(FieldPosition.X, FieldPosition.Y);
}
