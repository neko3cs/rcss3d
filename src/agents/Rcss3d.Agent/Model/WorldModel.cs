using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// World state shared by decision and skill layers. Currently holds time and game state only;
/// localization and ball tracking (F-06〜F-08) plug in here later.
/// </summary>
public sealed class WorldModel
{
    public double ServerTime { get; private set; }

    public double GameTime { get; private set; }

    public string PlayMode { get; private set; } = "Unknown";

    public TeamSide Side { get; private set; } = TeamSide.Unknown;

    public int? Unum { get; private set; }

    public int ScoreLeft { get; private set; }

    public int ScoreRight { get; private set; }

    public double? LastVisionTime { get; private set; }

    /// <summary><c>beam</c> is accepted only in these play modes (specification §1.5).</summary>
    public bool IsBeamable => PlayMode is "BeforeKickOff" or "Goal_Left" or "Goal_Right";

    public void Update(Perception perception, BodyModel body)
    {
        _ = body; // reserved for camera-to-field transforms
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
