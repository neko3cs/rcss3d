using System.Numerics;

namespace Rcss3d.Agent.Communication;

/// <summary>サーバーの生フレームを <see cref="Perception"/> に変換する。未知のタグは読み飛ばす。</summary>
public sealed class SExpParser
{
    /// <summary>1 フレームを解析する。関節角はここで内部表現（対称補正済み）へ変換する。</summary>
    public Perception Parse(string raw)
    {
        double? serverTime = null;
        GameStateInfo? gameState = null;
        Vector3? gyro = null;
        Vector3? accel = null;
        SExpNode? vision = null;
        var joints = new Dictionary<string, double>();
        var feet = new List<ForceResistance>();
        var heard = new List<HeardMessage>();

        foreach (var node in SExpReader.ReadAll(raw))
        {
            switch (node.Tag)
            {
                case "time":
                    if (SExpNode.TryParseFiniteNumber(node.FindAtom("now"), out var now))
                    {
                        serverTime = now;
                    }
                    break;
                case "GS":
                    gameState = ParseGameState(node);
                    break;
                case "HJ":
                    var name = node.FindAtom("n");
                    if (name is not null && SExpNode.TryParseFiniteNumber(node.FindAtom("ax"), out var angle))
                    {
                        joints[name] = JointSymmetry.Apply(name, angle);
                    }
                    break;
                case "GYR":
                    gyro = ParseVector(node.Find("rt")) ?? gyro;
                    break;
                case "ACC":
                    accel = ParseVector(node.Find("a")) ?? accel;
                    break;
                case "FRP":
                    var foot = node.FindAtom("n");
                    var point = ParseVector(node.Find("c"));
                    var force = ParseVector(node.Find("f"));
                    if (foot is not null && point is not null && force is not null)
                    {
                        feet.Add(new ForceResistance(foot, point.Value, force.Value));
                    }
                    break;
                case "See":
                    vision = node;
                    break;
                case "hear":
                    if (ParseHear(node) is { } message)
                    {
                        heard.Add(message);
                    }
                    break;
            }
        }

        return new Perception
        {
            ServerTime = serverTime,
            GameState = gameState,
            JointAngles = joints,
            Gyro = gyro,
            Accel = accel,
            FootForces = feet,
            HeardMessages = heard,
            Vision = vision,
            VisionObjects = vision is not null ? ParseVision(vision) : null,
        };
    }

    /// <summary>
    /// <c>See</c> ノードを構造化する（FCP <c>World_Parser.py</c> 準拠）。非有限の極座標を含む観測と未知のタグは捨てる。
    /// </summary>
    internal static VisionObservation ParseVision(SExpNode see)
    {
        PolarCoord? ball = null;
        var landmarks = new List<VisionLandmark>();
        var lines = new List<VisionLine>();
        var players = new List<VisionPlayer>();
        foreach (var child in see.Children)
        {
            switch (child.Tag)
            {
                case "B":
                    ball = ParsePolar(child.Find("pol")) ?? ball;
                    break;
                case { } tag when VisionObservation.FlagNames.Contains(tag) || VisionObservation.GoalPostNames.Contains(tag):
                    if (ParsePolar(child.Find("pol")) is { } landmark)
                    {
                        landmarks.Add(new VisionLandmark(tag, landmark));
                    }
                    break;
                case "L":
                    var ends = child.Children.Where(c => c.Tag == "pol").ToList();
                    if (ends.Count == 2 && ParsePolar(ends[0]) is { } start && ParsePolar(ends[1]) is { } end)
                    {
                        lines.Add(new VisionLine(start, end));
                    }
                    break;
                case "P":
                    players.Add(ParsePlayer(child));
                    break;
            }
        }
        return new VisionObservation { Ball = ball, Landmarks = landmarks, Lines = lines, Players = players };
    }

    /// <summary><c>(P (team T) (id n) (head (pol ...)) ...)</c> を解析する。非有限な部位は捨てる。</summary>
    private static VisionPlayer ParsePlayer(SExpNode node)
    {
        var team = node.FindAtom("team");
        int? id = SExpNode.TryParseFiniteNumber(node.FindAtom("id"), out var n) ? (int)n : null;
        var parts = new Dictionary<string, PolarCoord>();
        foreach (var child in node.Children)
        {
            if (child.Tag is { } tag and not ("team" or "id") && ParsePolar(child.Find("pol")) is { } polar)
            {
                parts[tag] = polar;
            }
        }
        return new VisionPlayer(team, id, parts);
    }

    /// <summary><c>(pol d h v)</c> を解析する。欠落・非有限値なら <c>null</c>。</summary>
    private static PolarCoord? ParsePolar(SExpNode? node)
    {
        if (node is null || node.Children.Count < 4)
        {
            return null;
        }
        return SExpNode.TryParseFiniteNumber(node.Children[1].Atom, out var d)
            && SExpNode.TryParseFiniteNumber(node.Children[2].Atom, out var h)
            && SExpNode.TryParseFiniteNumber(node.Children[3].Atom, out var v)
                ? new PolarCoord(d, h, v)
                : null;
    }

    /// <summary><c>GS</c> ノードを解析する。欠落・不正な項目は <c>null</c>。</summary>
    private static GameStateInfo ParseGameState(SExpNode node)
    {
        double? gameTime = SExpNode.TryParseFiniteNumber(node.FindAtom("t"), out var t) ? t : null;
        int? unum = SExpNode.TryParseFiniteNumber(node.FindAtom("unum"), out var u) ? (int)u : null;
        int? sl = SExpNode.TryParseFiniteNumber(node.FindAtom("sl"), out var l) ? (int)l : null;
        int? sr = SExpNode.TryParseFiniteNumber(node.FindAtom("sr"), out var r) ? (int)r : null;
        TeamSide? side = node.FindAtom("team") switch
        {
            "left" => TeamSide.Left,
            "right" => TeamSide.Right,
            _ => null, // 欠落・不正値は null とし、WorldModel が確定済みのサイドを維持する
        };
        return new GameStateInfo(gameTime, node.FindAtom("pm"), unum, side, sl, sr);
    }

    /// <summary><c>(tag x y z)</c> 形式を 3 次元ベクトルとして解析する。欠落・非有限値なら <c>null</c>。</summary>
    private static Vector3? ParseVector(SExpNode? node)
    {
        if (node is null || node.Children.Count < 4)
        {
            return null;
        }
        if (SExpNode.TryParseFiniteNumber(node.Children[1].Atom, out var x)
            && SExpNode.TryParseFiniteNumber(node.Children[2].Atom, out var y)
            && SExpNode.TryParseFiniteNumber(node.Children[3].Atom, out var z))
        {
            return new Vector3((float)x, (float)y, (float)z);
        }
        return null;
    }

    /// <summary><c>(hear &lt;team&gt; &lt;time&gt; self|&lt;direction&gt; &lt;msg&gt;)</c> を解析する。不正な形式なら <c>null</c>。</summary>
    private static HeardMessage? ParseHear(SExpNode node)
    {
        var c = node.Children;
        if (c.Count < 5 || c[1].Atom is not { } team || c[3].Atom is not { } dirAtom || c[4].Atom is not { } msg
            || !SExpNode.TryParseFiniteNumber(c[2].Atom, out var time))
        {
            return null;
        }
        double? direction;
        if (dirAtom == "self")
        {
            direction = null;
        }
        else if (SExpNode.TryParseFiniteNumber(dirAtom, out var d))
        {
            direction = d;
        }
        else
        {
            return null;
        }
        return new HeardMessage(team, time, direction, msg);
    }
}
