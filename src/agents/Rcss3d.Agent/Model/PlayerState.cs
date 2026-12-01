using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 視覚またはチーム通信（F-14）で把握した他選手（味方・相手）の推定状態。経路計画（F-16）の障害物やロール割り当て（F-13）に使う。
/// 視覚の位置は見えた部位の代表点（<c>head</c> 優先、無ければ見えた部位の平均）を自チーム基準のフィールド座標へ変換したもの、
/// 聴覚の位置は味方が自己申告した位置（z = 0）。
/// </summary>
/// <param name="Team">チーム名（欠落時は <c>null</c>）。</param>
/// <param name="Id">背番号（欠落時は <c>null</c>）。</param>
/// <param name="FieldPosition">自チーム基準のフィールド座標（m）。</param>
/// <param name="LastSeenTime">最終更新（視覚での観測または味方の発話の受信）時のサーバー時刻（s）。</param>
/// <param name="IsTeammate">自チームの選手か（自チーム名が未設定なら常に <c>false</c>）。</param>
/// <param name="IsFallen">味方の発話で転倒中と申告されたか（視覚だけでは判定できないため <c>false</c>）。</param>
/// <param name="LastHeardTime">最後にこの味方の発話を受信したサーバー時刻（s）。未受信なら <c>null</c>。</param>
public sealed record PlayerState(
    string? Team,
    int? Id,
    Vector3 FieldPosition,
    double LastSeenTime,
    bool IsTeammate,
    bool IsFallen = false,
    double? LastHeardTime = null)
{
    /// <summary>水平面上の位置（m）。</summary>
    public Vector2 Position2D => new(FieldPosition.X, FieldPosition.Y);
}
