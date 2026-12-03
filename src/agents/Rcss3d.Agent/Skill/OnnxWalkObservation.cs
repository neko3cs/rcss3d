using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// <see cref="OnnxWalkContract"/> どおりの float32 観測ベクトルを組み立てる（<c>src/tools/rl/spec.py</c> の <c>pack_observation</c> と同じ）。
/// 欠損・非有限値は 0。毎サイクルの割り当てを避けるため、呼び出し側のバッファへ書き込む。
/// </summary>
public static class OnnxWalkObservation
{
    /// <summary>身体モデルの最新センサー値と速度指令・歩行位相から観測を書き込む。</summary>
    /// <param name="destination">長さ <see cref="OnnxWalkContract.ObservationDimension"/> 以上のバッファ。</param>
    /// <param name="body">関節角（deg・論理座標）・ジャイロ・加速度・足圧を持つ身体モデル。</param>
    /// <param name="command">速度指令（正規化して使う）。</param>
    /// <param name="phase">2 ステップ周期の歩行位相 φ（[0, 1)、非有限値は 0）。</param>
    public static void Fill(Span<float> destination, BodyModel body, WalkCommand command, double phase = 0.0) =>
        Fill(destination, body.CurrentAngles, body.Gyro, body.Accel, body.LeftFootForce, body.RightFootForce, command, phase);

    /// <summary>センサー値から観測を書き込む。</summary>
    /// <param name="destination">長さ <see cref="OnnxWalkContract.ObservationDimension"/> 以上のバッファ。</param>
    /// <param name="jointAnglesDeg">関節角（deg・論理座標）。</param>
    /// <param name="gyro">胴体ジャイロ（deg/s）。</param>
    /// <param name="accel">胴体加速度（m/s²）。</param>
    /// <param name="leftFoot">左足の足圧（接触なしは <c>null</c>）。</param>
    /// <param name="rightFoot">右足の足圧（接触なしは <c>null</c>）。</param>
    /// <param name="command">速度指令（正規化して使う）。</param>
    /// <param name="phase">2 ステップ周期の歩行位相 φ（[0, 1)、非有限値は 0）。sin 2πφ・cos 2πφ を書き込む。</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> が短い。</exception>
    public static void Fill(
        Span<float> destination,
        IReadOnlyDictionary<string, double> jointAnglesDeg,
        Vector3 gyro,
        Vector3 accel,
        ForceResistance? leftFoot,
        ForceResistance? rightFoot,
        WalkCommand command,
        double phase = 0.0)
    {
        if (destination.Length < OnnxWalkContract.ObservationDimension)
        {
            throw new ArgumentException($"destination must hold {OnnxWalkContract.ObservationDimension} floats.", nameof(destination));
        }
        destination[..OnnxWalkContract.ObservationDimension].Clear();

        var names = OnnxWalkContract.JointNames;
        for (var i = 0; i < names.Count; i++)
        {
            destination[i] = Scaled(jointAnglesDeg.GetValueOrDefault(names[i]), OnnxWalkContract.JointObsScale);
        }
        WriteVector(destination, OnnxWalkContract.GyroOffset, gyro, OnnxWalkContract.GyroObsScale);
        WriteVector(destination, OnnxWalkContract.AccelOffset, accel, OnnxWalkContract.AccelObsScale);
        WriteFoot(destination, OnnxWalkContract.LeftFootOffset, leftFoot);
        WriteFoot(destination, OnnxWalkContract.RightFootOffset, rightFoot);
        var target = command.Normalize();
        destination[OnnxWalkContract.TargetOffset] = (float)target.Forward;
        destination[OnnxWalkContract.TargetOffset + 1] = (float)target.Sideways;
        destination[OnnxWalkContract.TargetOffset + 2] = (float)target.Turn;
        var angle = 2.0 * Math.PI * (double.IsFinite(phase) ? phase : 0.0);
        destination[OnnxWalkContract.PhaseOffset] = (float)Math.Sin(angle);
        destination[OnnxWalkContract.PhaseOffset + 1] = (float)Math.Cos(angle);
    }

    /// <summary>観測を新しい配列として返す（テスト・診断用。毎サイクルの実行には <see cref="Fill(Span{float}, BodyModel, WalkCommand, double)"/> を使う）。</summary>
    /// <param name="body">身体モデル。</param>
    /// <param name="command">速度指令。</param>
    /// <param name="phase">2 ステップ周期の歩行位相 φ（[0, 1)）。</param>
    public static float[] Build(BodyModel body, WalkCommand command, double phase = 0.0)
    {
        var observation = new float[OnnxWalkContract.ObservationDimension];
        Fill(observation, body, command, phase);
        return observation;
    }

    /// <summary>足の作用点と力を書き込む。接触なし（<c>null</c>）は 0 のまま。</summary>
    private static void WriteFoot(Span<float> destination, int offset, ForceResistance? foot)
    {
        if (foot is null)
        {
            return;
        }
        WriteVector(destination, offset, foot.Point, OnnxWalkContract.FootPointObsScale);
        WriteVector(destination, offset + 3, foot.Force, OnnxWalkContract.FootForceObsScale);
    }

    /// <summary>3 成分を係数倍して書き込む。</summary>
    private static void WriteVector(Span<float> destination, int offset, Vector3 value, double scale)
    {
        destination[offset] = Scaled(value.X, scale);
        destination[offset + 1] = Scaled(value.Y, scale);
        destination[offset + 2] = Scaled(value.Z, scale);
    }

    /// <summary>非有限値を 0 にして係数倍し、float32 にする（Python 側と同じく double で掛けてから丸める）。</summary>
    private static float Scaled(double value, double scale) => double.IsFinite(value) ? (float)(value * scale) : 0f;
}
