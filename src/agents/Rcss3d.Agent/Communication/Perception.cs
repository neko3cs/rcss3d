using System.Numerics;

namespace Rcss3d.Agent.Communication;

/// <summary>チームのサイド。</summary>
public enum TeamSide
{
    /// <summary>未確定。</summary>
    Unknown,

    /// <summary>左チーム。</summary>
    Left,

    /// <summary>右チーム。</summary>
    Right,
}

/// <summary><c>GS</c> 知覚器の内容。フレームに含まれない項目は <c>null</c>。</summary>
/// <param name="GameTime">試合時間（s）。</param>
/// <param name="PlayMode">プレイモード。</param>
/// <param name="Unum">割り当てられた背番号。</param>
/// <param name="Side">自チームのサイド。</param>
/// <param name="ScoreLeft">左チームの得点。</param>
/// <param name="ScoreRight">右チームの得点。</param>
public sealed record GameStateInfo(
    double? GameTime,
    string? PlayMode,
    int? Unum,
    TeamSide? Side,
    int? ScoreLeft,
    int? ScoreRight);

/// <summary>足裏の圧力（<c>FRP</c>）。足ローカル座標系。</summary>
/// <param name="Name">足の名前（<c>lf</c> / <c>rf</c> など）。</param>
/// <param name="Point">作用点（m）。</param>
/// <param name="Force">力ベクトル（N）。</param>
public sealed record ForceResistance(string Name, Vector3 Point, Vector3 Force);

/// <summary><c>hear</c> メッセージ。</summary>
/// <param name="Team">発話者のチーム名。</param>
/// <param name="Time">受信時のサーバー時刻（s）。</param>
/// <param name="Direction">音源方向（deg）。自分の発話なら <c>null</c>。</param>
/// <param name="Message">メッセージ本文。</param>
public sealed record HeardMessage(string Team, double Time, double? Direction, string Message);

/// <summary>1 サーバーフレームで知覚した内容（Sense ステップ）。関節角は内部表現（対称補正済み）。</summary>
public sealed class Perception
{
    /// <summary>サーバー時刻（s）。フレームに無ければ <c>null</c>。</summary>
    public double? ServerTime { get; init; }

    /// <summary>試合状態。フレームに無ければ <c>null</c>。</summary>
    public GameStateInfo? GameState { get; init; }

    /// <summary>知覚器名（例: <c>laj1</c>）→ 関節角（deg・対称補正済み）。</summary>
    public required IReadOnlyDictionary<string, double> JointAngles { get; init; }

    /// <summary>胴体の角速度（deg/s）。</summary>
    public Vector3? Gyro { get; init; }

    /// <summary>胴体の加速度（m/s²）。</summary>
    public Vector3? Accel { get; init; }

    /// <summary>足裏の圧力センサ値。</summary>
    public required IReadOnlyList<ForceResistance> FootForces { get; init; }

    /// <summary>受信した <c>hear</c> メッセージ。</summary>
    public required IReadOnlyList<HeardMessage> HeardMessages { get; init; }

    /// <summary>生の <c>See</c> ノード（カメラ相対の極座標）。このサイクルに視覚情報が無ければ <c>null</c>。</summary>
    public SExpNode? Vision { get; init; }

    /// <summary><see cref="Vision"/> を構造化した視覚情報（F-06）。視覚情報が無ければ <c>null</c>。</summary>
    public VisionObservation? VisionObjects { get; init; }

    /// <summary>視覚情報を含むか。</summary>
    public bool HasVision => Vision is not null;
}
