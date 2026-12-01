using System.Globalization;
using System.Text;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Communication;

/// <summary>Builds the outgoing effector S-expression for one cycle. Always terminates with <c>(syn)</c>.</summary>
public sealed class EffectorBuilder
{
    private readonly StringBuilder _sb = new();

    /// <summary>Adds a hinge velocity command. <paramref name="velocity"/> is rad/s in internal convention.</summary>
    public EffectorBuilder AddJointVelocity(JointInfo joint, double velocity)
    {
        var finite = double.IsFinite(velocity) ? velocity : 0.0;
        var serverVelocity = JointSymmetry.Apply(joint.Perceptor, finite) + 0.0; // + 0.0 turns -0 into 0
        _sb.Append(CultureInfo.InvariantCulture, $"({joint.Effector} {serverVelocity:0.#####})");
        return this;
    }

    public EffectorBuilder AddBeam(double x, double y, double rotationDeg)
    {
        var bx = double.IsFinite(x) ? x : 0.0;
        var by = double.IsFinite(y) ? y : 0.0;
        var brot = double.IsFinite(rotationDeg) ? rotationDeg : 0.0;
        _sb.Append(CultureInfo.InvariantCulture, $"(beam {bx:0.###} {by:0.###} {brot:0.###})");
        return this;
    }

    /// <summary>
    /// Adds a <c>say</c> command (specification §1.7). Besides the 1–20 printable ASCII characters without spaces or
    /// parentheses, sequences known to truncate the message are rejected: <c>'</c>, <c>"</c>, a trailing or repeated
    /// <c>\</c>, and a leading <c>;</c> (FCP <c>Radio.py</c>).
    /// </summary>
    public EffectorBuilder AddSay(string message)
    {
        if (message.Length is 0 or > 20 || !message.All(c => c is >= '!' and <= '~' and not '(' and not ')'))
        {
            throw new ArgumentException("say message must be 1-20 printable ASCII characters without spaces or parentheses.", nameof(message));
        }
        if (message.AsSpan().ContainsAny('\'', '"') || message.EndsWith('\\') || message.Contains(@"\\", StringComparison.Ordinal)
            || message.StartsWith(';'))
        {
            throw new ArgumentException("say message must not contain quotes, a trailing or repeated backslash, or a leading semicolon.", nameof(message));
        }
        _sb.Append("(say ").Append(message).Append(')');
        return this;
    }

    /// <summary>Returns the message with the trailing <c>(syn)</c> and resets the builder.</summary>
    public string Build()
    {
        _sb.Append("(syn)");
        var result = _sb.ToString();
        _sb.Clear();
        return result;
    }

    public static string Scene(int? robotType) => robotType is { } type
        ? $"(scene rsg/agent/nao/nao_hetero.rsg {type})"
        : "(scene rsg/agent/nao/nao.rsg)";

    public static string Init(int unum, string teamName) => $"(init (unum {unum})(teamname {teamName}))";
}
