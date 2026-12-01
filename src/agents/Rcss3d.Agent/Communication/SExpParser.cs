using System.Numerics;

namespace Rcss3d.Agent.Communication;

/// <summary>Converts a raw server frame into a <see cref="Perception"/>. Unknown tags are skipped.</summary>
public sealed class SExpParser
{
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
        };
    }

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
            _ => null, // absent or invalid: keep the side already confirmed by WorldModel
        };
        return new GameStateInfo(gameTime, node.FindAtom("pm"), unum, side, sl, sr);
    }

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

    // (hear <team> <time> self|<direction> <msg>)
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
