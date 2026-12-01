using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// 能動視覚（F-10）: 首の 2 関節（<c>hj1</c>/<c>hj2</c>）だけを出力する。ボールが新しく観測されていれば視野中央へ追従し、
/// 見失っていれば左右 ±<see cref="SweepLimitDeg"/> を往復しながら、往路・復路ごとにピッチを上下させてボールとランドマークを探す
/// （FCP <c>behaviors/Head.py</c> の探索に相当）。ボディスキルの目標に上書き合成して使う。
/// </summary>
public sealed class HeadSkill : ISkill
{
    /// <summary>探索時のヨー振り幅（deg）。</summary>
    public const double SweepLimitDeg = 100.0;

    /// <summary>探索時のヨー角速度（deg/s）。</summary>
    public const double SweepSpeedDegPerSec = 90.0;

    /// <summary>探索時の下向きピッチ（deg、近くのボール向け。FCP <c>Head.HEAD_PITCH</c> = −35）。</summary>
    public const double SearchPitchLowDeg = -35.0;

    /// <summary>探索時の浅いピッチ（deg、遠くのフラッグ・ゴール向け）。</summary>
    public const double SearchPitchHighDeg = -10.0;

    /// <summary>これより近い（水平距離 m）ボールはヨーを正面に固定する（FCP <c>Head.py</c> と同じ 0.12 m）。</summary>
    public const double NearBallDistance = 0.12;

    /// <summary>スキル名。</summary>
    public string Name => "Head";

    /// <summary>常に中断可能。</summary>
    public bool Interruptible => true;

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>首の目標角（deg・内部表現）を返す。可動域でクランプ済み。</summary>
    public JointTargets Execute(WorldModel world, BodyModel body)
    {
        var (yaw, pitch) = world.IsBallFresh ? Track(world.Ball, body.Type.Links) : Sweep(world.ServerTime);
        return new JointTargets
        {
            ["hj1"] = body.Type.FindJoint("hj1")?.Clamp(yaw) ?? yaw,
            ["hj2"] = body.Type.FindJoint("hj2")?.Clamp(pitch) ?? pitch,
        };
    }

    /// <summary>終了しない（常に <c>false</c>）。</summary>
    public bool IsFinished() => false;

    /// <summary>状態を持たないため何もしない。</summary>
    public void Reset()
    {
    }

    /// <summary>胴体基準のボール位置を首のピッチ軸から見た向き（ヨー・ピッチ、deg）を求める。</summary>
    internal static (double YawDeg, double PitchDeg) Track(BallState ball, RobotLinkParams links)
    {
        var b = ball.TorsoPosition;
        var horizontal = Math.Sqrt(((double)b.X * b.X) + ((double)b.Y * b.Y));
        var yaw = horizontal > NearBallDistance ? double.RadiansToDegrees(Math.Atan2(b.Y, b.X)) : 0.0;
        var pivotHeight = links.TorsoToNeckZ + links.NeckToHeadPitchZ;
        var pitch = double.RadiansToDegrees(Math.Atan2(b.Z - pivotHeight, horizontal));
        return (yaw, pitch);
    }

    /// <summary>
    /// サーバー時刻 <paramref name="time"/> における探索姿勢。ヨーは ±<see cref="SweepLimitDeg"/> の三角波、
    /// ピッチは往路で <see cref="SearchPitchLowDeg"/>、復路で <see cref="SearchPitchHighDeg"/>。
    /// </summary>
    internal static (double YawDeg, double PitchDeg) Sweep(double time)
    {
        var span = 2.0 * SweepLimitDeg;
        var travel = Math.Max(0.0, time) * SweepSpeedDegPerSec;
        var phase = travel % (2.0 * span);
        var yaw = phase < span ? -SweepLimitDeg + phase : SweepLimitDeg - (phase - span);
        var pitch = phase < span ? SearchPitchLowDeg : SearchPitchHighDeg;
        return (yaw, pitch);
    }
}
