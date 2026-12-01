namespace Rcss3d.Agent.Skill;

/// <summary>
/// 全方位歩行の指令（F-11）。各成分は <see cref="WalkParameters"/> の最大歩幅に対する比（無次元・[-1, 1]）で、
/// 実速度は前後 <c>Forward × MaxStepX / StepPeriod</c>（m/s）、左右 <c>Sideways × MaxStepY / (2 × StepPeriod)</c>（m/s）、
/// 旋回 <c>Turn × MaxTurnDeg / (2 × StepPeriod)</c>（deg/s）となる。
/// </summary>
/// <param name="Forward">前後の速度比（前が正）。</param>
/// <param name="Sideways">左右の速度比（左が正）。</param>
/// <param name="Turn">旋回の速度比（左回りが正）。</param>
public readonly record struct WalkCommand(double Forward, double Sideways, double Turn)
{
    /// <summary>停止（全成分 0）。</summary>
    public static WalkCommand Stop => default;

    /// <summary>全成分が 0 か。</summary>
    public bool IsStop => Forward == 0.0 && Sideways == 0.0 && Turn == 0.0;

    /// <summary>非有限値（<c>NaN</c>/<c>Infinity</c>）を 0 に置き換え、各成分を [-1, 1] にクランプした指令を返す。</summary>
    public WalkCommand Normalize() => new(Sanitize(Forward), Sanitize(Sideways), Sanitize(Turn));

    /// <summary>
    /// 各成分を <paramref name="target"/> へ最大 <paramref name="maxDelta"/> だけ近づけた指令を返す（加減速ランプ）。
    /// <paramref name="maxDelta"/> が 0 以下または非有限なら変化させない。
    /// </summary>
    public WalkCommand MoveTowards(WalkCommand target, double maxDelta) =>
        !double.IsFinite(maxDelta) || maxDelta <= 0.0
            ? this
            : new(
                Step(Forward, target.Forward, maxDelta),
                Step(Sideways, target.Sideways, maxDelta),
                Step(Turn, target.Turn, maxDelta));

    /// <summary>非有限値を 0 にし、[-1, 1] にクランプする。</summary>
    private static double Sanitize(double value) => double.IsFinite(value) ? Math.Clamp(value, -1.0, 1.0) : 0.0;

    /// <summary>
    /// <paramref name="current"/> を <paramref name="target"/> へ最大 <paramref name="maxDelta"/> だけ近づける。
    /// 残差が上限以内なら丸め誤差を残さず目標値ちょうどにする（停止判定 <see cref="IsStop"/> のため）。
    /// </summary>
    private static double Step(double current, double target, double maxDelta)
    {
        var delta = target - current;
        return Math.Abs(delta) <= maxDelta ? target : current + Math.CopySign(maxDelta, delta);
    }
}
