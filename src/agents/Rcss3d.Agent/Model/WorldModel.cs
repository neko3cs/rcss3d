using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 意思決定層とスキル層が共有する世界状態。現状は時刻と試合状態のみ保持し、
/// 自己位置推定やボール追跡（F-06〜F-08）は今後ここに追加する。
/// </summary>
public sealed class WorldModel
{
    /// <summary>サーバー時刻（s、<c>time now</c>）。</summary>
    public double ServerTime { get; private set; }

    /// <summary>試合時間（s、<c>GS t</c>）。</summary>
    public double GameTime { get; private set; }

    /// <summary>現在のプレイモード（例: <c>BeforeKickOff</c>）。</summary>
    public string PlayMode { get; private set; } = "Unknown";

    /// <summary>自チームのサイド。</summary>
    public TeamSide Side { get; private set; } = TeamSide.Unknown;

    /// <summary>サーバーが割り当てた背番号（未受信なら <c>null</c>）。</summary>
    public int? Unum { get; private set; }

    /// <summary>左チームの得点。</summary>
    public int ScoreLeft { get; private set; }

    /// <summary>右チームの得点。</summary>
    public int ScoreRight { get; private set; }

    /// <summary>最後に視覚情報を受信したサーバー時刻（s）。未受信なら <c>null</c>。</summary>
    public double? LastVisionTime { get; private set; }

    /// <summary><c>beam</c> が受理されるプレイモードか（仕様 §1.5）。</summary>
    public bool IsBeamable => PlayMode is "BeforeKickOff" or "Goal_Left" or "Goal_Right";

    /// <summary>知覚情報で世界状態を更新する。フレームに含まれない項目は前回値を維持する。</summary>
    public void Update(Perception perception, BodyModel body)
    {
        _ = body; // カメラ座標 → フィールド座標変換用に予約
        if (perception.ServerTime is { } now)
        {
            ServerTime = now;
        }
        if (perception.GameState is { } gs)
        {
            GameTime = gs.GameTime ?? GameTime;
            PlayMode = gs.PlayMode ?? PlayMode;
            Side = gs.Side ?? Side;
            Unum = gs.Unum ?? Unum;
            ScoreLeft = gs.ScoreLeft ?? ScoreLeft;
            ScoreRight = gs.ScoreRight ?? ScoreRight;
        }
        if (perception.HasVision)
        {
            LastVisionTime = ServerTime;
        }
    }
}
