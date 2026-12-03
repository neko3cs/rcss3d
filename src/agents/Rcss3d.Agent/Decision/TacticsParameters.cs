using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>
/// チーム戦術（F-13・F-18）の連続パラメータ。フォーメーションの基準位置オフセットとボール追従比率、チェイサー選出の転倒ペナルティ、
/// パス・シュート・ドリブル判定（<see cref="BallActionSelector"/>）の閾値を外部 JSON から調整できる。既定値は従来の定数と同値。
/// </summary>
public sealed record TacticsParameters : ISkillParameters
{
    /// <summary>既定の戦術係数。</summary>
    public static TacticsParameters Default { get; } = new();

    /// <summary>ディフェンダー枠の基準 x に加えるオフセット（m、[-3, 3]）。</summary>
    public double DefenderBaseXOffset { get; init; }

    /// <summary>サポーター枠の基準 x に加えるオフセット（m、[-3, 3]）。</summary>
    public double SupporterBaseXOffset { get; init; }

    /// <summary>フォワード枠の基準 x に加えるオフセット（m、[-3, 3]）。</summary>
    public double ForwardBaseXOffset { get; init; }

    /// <summary>ディフェンダー枠がボールの x に追従する比率（[0, 1.2]）。</summary>
    public double DefenderShiftX { get; init; } = 0.5;

    /// <summary>ディフェンダー枠がボールの y に追従する比率（[0, 1]）。</summary>
    public double DefenderShiftY { get; init; } = 0.35;

    /// <summary>サポーター枠がボールの x に追従する比率（[0, 1.2]）。</summary>
    public double SupporterShiftX { get; init; } = 0.65;

    /// <summary>サポーター枠がボールの y に追従する比率（[0, 1]）。</summary>
    public double SupporterShiftY { get; init; } = 0.45;

    /// <summary>フォワード枠がボールの x に追従する比率（[0, 1.2]）。</summary>
    public double ForwardShiftX { get; init; } = 0.8;

    /// <summary>フォワード枠がボールの y に追従する比率（[0, 1]）。</summary>
    public double ForwardShiftY { get; init; } = 0.4;

    /// <summary>GK がボールの y に追従する比率（[0, 0.5]）。</summary>
    public double GoalkeeperShiftY { get; init; } = 0.1;

    /// <summary>チェイサー選択で転倒中の選手に加える距離のペナルティ（m、[0, 10]）。</summary>
    public double FallenPenalty { get; init; } = 3.0;

    /// <summary>キックの進路から相手選手がこの距離（m）以内なら塞がれているとみなす（[0.2, 2.5]）。</summary>
    public double LaneBlockRadius { get; init; } = 0.8;

    /// <summary>シュートの進路を塞ぐか判定する相手選手の、ボールからの距離の上限（m、[1, 12]）。</summary>
    public double ShotBlockCheckDistance { get; init; } = 4.0;

    /// <summary>パスの最短距離（m、[0.5, 5]）。</summary>
    public double PassMinDistance { get; init; } = 1.5;

    /// <summary>パスの最長距離（m、[3, 15]）。</summary>
    public double PassMaxDistance { get; init; } = 8.0;

    /// <summary>パスの受け手がボールよりこの距離（m）以上前にいること（[-2, 5]）。</summary>
    public double PassMinAdvance { get; init; } = 1.0;

    /// <summary>シュートを選ぶボールから相手ゴール中央までの距離の上限（m、[2, 20]）。これより遠ければパス・ドリブルを検討する。</summary>
    public double ShootMaxDistance { get; init; } = 8.0;

    /// <summary>ドリブルの進路が空いているか判定する、ボールから前方への距離（m、[0.5, 6]）。</summary>
    public double DribbleLookAhead { get; init; } = 2.0;

    /// <summary>各係数の範囲と <see cref="PassMinDistance"/> &lt; <see cref="PassMaxDistance"/> を検証する。</summary>
    /// <exception cref="SkillParameterException">範囲外、または最短距離が最長距離以上のとき。</exception>
    public void Validate()
    {
        Check(nameof(DefenderBaseXOffset), DefenderBaseXOffset, -3.0, 3.0);
        Check(nameof(SupporterBaseXOffset), SupporterBaseXOffset, -3.0, 3.0);
        Check(nameof(ForwardBaseXOffset), ForwardBaseXOffset, -3.0, 3.0);
        Check(nameof(DefenderShiftX), DefenderShiftX, 0.0, 1.2);
        Check(nameof(DefenderShiftY), DefenderShiftY, 0.0, 1.0);
        Check(nameof(SupporterShiftX), SupporterShiftX, 0.0, 1.2);
        Check(nameof(SupporterShiftY), SupporterShiftY, 0.0, 1.0);
        Check(nameof(ForwardShiftX), ForwardShiftX, 0.0, 1.2);
        Check(nameof(ForwardShiftY), ForwardShiftY, 0.0, 1.0);
        Check(nameof(GoalkeeperShiftY), GoalkeeperShiftY, 0.0, 0.5);
        Check(nameof(FallenPenalty), FallenPenalty, 0.0, 10.0);
        Check(nameof(LaneBlockRadius), LaneBlockRadius, 0.2, 2.5);
        Check(nameof(ShotBlockCheckDistance), ShotBlockCheckDistance, 1.0, 12.0);
        Check(nameof(PassMinDistance), PassMinDistance, 0.5, 5.0);
        Check(nameof(PassMaxDistance), PassMaxDistance, 3.0, 15.0);
        Check(nameof(PassMinAdvance), PassMinAdvance, -2.0, 5.0);
        Check(nameof(ShootMaxDistance), ShootMaxDistance, 2.0, 20.0);
        Check(nameof(DribbleLookAhead), DribbleLookAhead, 0.5, 6.0);
        if (PassMinDistance >= PassMaxDistance)
        {
            throw new SkillParameterException(
                $"Parameter 'passMinDistance' must be less than 'passMaxDistance' (got {PassMinDistance} >= {PassMaxDistance}).");
        }
    }

    /// <summary>値が有限で [<paramref name="min"/>, <paramref name="max"/>] に収まることを検証する。</summary>
    private static void Check(string name, double value, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
        {
            throw new SkillParameterException(
                $"Parameter '{char.ToLowerInvariant(name[0])}{name[1..]}' is out of range [{min}, {max}] (got {value}).");
        }
    }
}
