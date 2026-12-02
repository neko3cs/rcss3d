using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Decision;

/// <summary>チーム戦術（F-13）における選手の役割。</summary>
public enum TeamRole
{
    /// <summary>ゴールキーパー（背番号 1 に固定）。</summary>
    Goalkeeper,

    /// <summary>ボールを追ってキック・パスする選手（チームで 1 人）。</summary>
    Chaser,

    /// <summary>ディフェンダー（フォーメーションの最終ライン）。</summary>
    Defender,

    /// <summary>ミッドフィルダー（チェイサーを後方から支える）。</summary>
    Supporter,

    /// <summary>フォワード（パスの受け手）。</summary>
    Forward,
}

/// <summary><see cref="TeamRole"/> の表示用ラベル（RoboViz・ログ）。</summary>
public static class TeamRoleExtensions
{
    /// <summary>役割の 2 文字ラベル（<c>GK</c>/<c>CH</c>/<c>DF</c>/<c>SP</c>/<c>FW</c>）を返す。</summary>
    public static string ToLabel(this TeamRole role) => role switch
    {
        TeamRole.Goalkeeper => "GK",
        TeamRole.Chaser => "CH",
        TeamRole.Defender => "DF",
        TeamRole.Supporter => "SP",
        TeamRole.Forward => "FW",
        _ => "??",
    };
}

/// <summary>フォーメーションの 1 枠。</summary>
/// <param name="Index">枠番号（0 = GK、1〜4 = DF、5〜7 = MF、8〜10 = FW）。</param>
/// <param name="Role">枠の役割。</param>
/// <param name="Position">目標位置（m、自チーム基準）。</param>
public readonly record struct FormationSlot(int Index, TeamRole Role, Vector2 Position);

/// <summary>
/// 11 人の 4-3-3 フォーメーション（F-13）。ボール位置に応じて各枠の目標位置を連続的にずらし（ボールが動くと滑らかに追従する）、
/// フィールド内（x ∈ [−15, 15]、y ∈ [−10, 10] から余白を除いた範囲）に収める。GK は常に自陣ゴール前に留まる。
/// 座標はすべて自チーム基準のフィールド座標（自陣ゴールが −x）。
/// </summary>
public static class Formation
{
    /// <summary>フォーメーションの枠数（= チーム人数）。</summary>
    public const int SlotCount = 11;

    /// <summary>フィールド端から確保する余白（m）。</summary>
    public const double FieldMargin = 0.5;

    /// <summary>GK の x（m、ゴールラインの 1 m 前）。</summary>
    public const double GoalkeeperX = -14.0;

    /// <summary>GK がボールの y に合わせて動く範囲（m、ゴール幅の内側）。</summary>
    public const double GoalkeeperMaxY = 0.8;

    /// <summary>GK の y がボールの y に追従する比率。</summary>
    public const double GoalkeeperShiftY = 0.1;

    /// <summary>フィールドプレーヤーの x の下限（m、GK より前に保つ）。</summary>
    public const double FieldPlayerMinX = -13.0;

    /// <summary>キックオフ時の配置の x の上限（m）。beam は自陣（x ≤ 0）のみ有効なうえ、センターサークル手前に留める。</summary>
    public const double KickOffMaxX = -0.3;

    /// <summary>ボールが原点にあるときの各枠の基準位置と、ボールの x・y に追従する比率。</summary>
    private static readonly (TeamRole Role, Vector2 Base, float ShiftX, float ShiftY)[] Slots =
    [
        (TeamRole.Goalkeeper, new(-14.0f, 0.0f), 0.0f, 0.0f),
        (TeamRole.Defender, new(-9.0f, 5.0f), 0.5f, 0.35f),
        (TeamRole.Defender, new(-10.0f, 1.8f), 0.5f, 0.35f),
        (TeamRole.Defender, new(-10.0f, -1.8f), 0.5f, 0.35f),
        (TeamRole.Defender, new(-9.0f, -5.0f), 0.5f, 0.35f),
        (TeamRole.Supporter, new(-4.5f, 3.5f), 0.65f, 0.45f),
        (TeamRole.Supporter, new(-5.5f, 0.0f), 0.65f, 0.45f),
        (TeamRole.Supporter, new(-4.5f, -3.5f), 0.65f, 0.45f),
        (TeamRole.Forward, new(-1.5f, 5.5f), 0.8f, 0.4f),
        (TeamRole.Forward, new(-1.0f, 0.0f), 0.8f, 0.4f),
        (TeamRole.Forward, new(-1.5f, -5.5f), 0.8f, 0.4f),
    ];

    /// <summary>
    /// 背番号 1〜11 のキックオフ時の配置（m、自チーム基準）。GK・DF 4・MF 3・FW 3 の順で、すべて x ≤ <see cref="KickOffMaxX"/>。
    /// </summary>
    private static readonly Vector2[] KickOffPositions =
    [
        new(-14.0f, 0.0f),
        new(-10.0f, 5.0f),
        new(-11.0f, 1.8f),
        new(-11.0f, -1.8f),
        new(-10.0f, -5.0f),
        new(-6.0f, 3.5f),
        new(-6.5f, 0.0f),
        new(-6.0f, -3.5f),
        new(-1.5f, 5.0f),
        new(-0.5f, 0.0f),
        new(-1.5f, -5.0f),
    ];

    /// <summary>
    /// GK 以外の枠を埋める優先順（少人数チームで重要な枠から使う）: 中央 MF → 中央 FW → 中央 DF 2 → 左右 MF → 左右 FW → 左右 DF。
    /// </summary>
    public static IReadOnlyList<int> FieldSlotPriority { get; } = [6, 9, 2, 3, 5, 7, 8, 10, 1, 4];

    /// <summary>
    /// ボール位置 <paramref name="ball"/> に応じた全 11 枠の目標位置を返す（枠番号順）。
    /// 各枠は基準位置 + ボール位置 × 追従比率で、フィールド内に収める。GK はゴール前に留まりボールの y に少しだけ寄る。
    /// 非有限のボール位置は原点とみなす。
    /// </summary>
    /// <param name="ball">ボール位置（m、自チーム基準）。</param>
    /// <param name="tactics">戦術係数。<c>null</c> なら <see cref="TacticsParameters.Default"/>。</param>
    public static IReadOnlyList<FormationSlot> ComputeSlots(Vector2 ball, TacticsParameters? tactics = null)
    {
        var t = tactics ?? TacticsParameters.Default;
        if (!float.IsFinite(ball.X) || !float.IsFinite(ball.Y))
        {
            ball = Vector2.Zero;
        }
        var maxX = (float)((FieldLandmarks.FieldLength / 2.0) - FieldMargin);
        var maxY = (float)((FieldLandmarks.FieldWidth / 2.0) - FieldMargin);
        var slots = new FormationSlot[SlotCount];
        for (var i = 0; i < SlotCount; i++)
        {
            var (role, basePosition, _, _) = Slots[i];
            var (offsetX, shiftX, shiftY) = role switch
            {
                TeamRole.Defender => (t.DefenderBaseXOffset, t.DefenderShiftX, t.DefenderShiftY),
                TeamRole.Supporter => (t.SupporterBaseXOffset, t.SupporterShiftX, t.SupporterShiftY),
                _ => (t.ForwardBaseXOffset, t.ForwardShiftX, t.ForwardShiftY),
            };
            Vector2 position;
            if (role == TeamRole.Goalkeeper)
            {
                position = new Vector2(
                    (float)GoalkeeperX,
                    (float)Math.Clamp(ball.Y * t.GoalkeeperShiftY, -GoalkeeperMaxY, GoalkeeperMaxY));
            }
            else
            {
                position = new Vector2(
                    Math.Clamp(basePosition.X + (float)offsetX + (ball.X * (float)shiftX), (float)FieldPlayerMinX, maxX),
                    Math.Clamp(basePosition.Y + (ball.Y * (float)shiftY), -maxY, maxY));
            }
            slots[i] = new FormationSlot(i, role, position);
        }
        return slots;
    }

    /// <summary>背番号 <paramref name="unum"/>（1〜11）のキックオフ時の配置（m、自チーム基準、x ≤ <see cref="KickOffMaxX"/>）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">背番号が 1〜11 でない。</exception>
    public static Vector2 KickOffPosition(int unum)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unum, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unum, SlotCount);
        return KickOffPositions[unum - 1];
    }
}
