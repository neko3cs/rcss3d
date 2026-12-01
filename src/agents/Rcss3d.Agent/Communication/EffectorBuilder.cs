using System.Globalization;
using System.Text;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Communication;

/// <summary>1 サイクル分の送信用エフェクタ S 式を組み立てる。末尾は必ず <c>(syn)</c>。</summary>
public sealed class EffectorBuilder
{
    /// <summary>組み立て中のメッセージ。</summary>
    private readonly StringBuilder _sb = new();

    /// <summary>ヒンジ関節の速度指令を追加する。<paramref name="velocity"/> は rad/s・内部表現（非有限値は 0）。</summary>
    public EffectorBuilder AddJointVelocity(JointInfo joint, double velocity)
    {
        var finite = double.IsFinite(velocity) ? velocity : 0.0;
        var serverVelocity = JointSymmetry.Apply(joint.Perceptor, finite) + 0.0; // + 0.0 で -0 を 0 にし "-0" 出力を防ぐ
        _sb.Append(CultureInfo.InvariantCulture, $"({joint.Effector} {serverVelocity:0.#####})");
        return this;
    }

    /// <summary><c>beam</c> 指令を追加する。x/y は m（自チーム基準）、向きは deg。非有限値は 0 に置き換える。</summary>
    public EffectorBuilder AddBeam(double x, double y, double rotationDeg)
    {
        var bx = double.IsFinite(x) ? x : 0.0;
        var by = double.IsFinite(y) ? y : 0.0;
        var brot = double.IsFinite(rotationDeg) ? rotationDeg : 0.0;
        _sb.Append(CultureInfo.InvariantCulture, $"(beam {bx:0.###} {by:0.###} {brot:0.###})");
        return this;
    }

    /// <summary>
    /// <c>say</c> 指令を追加する（仕様 §1.7）。空白・括弧を含まない 1〜20 文字の印字可能 ASCII に加え、メッセージが
    /// 切り詰められる <c>'</c>、<c>"</c>、末尾または連続する <c>\</c>、先頭の <c>;</c> を拒否する（FCP <c>Radio.py</c>）。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="message"/> が上記の制約に違反する。</exception>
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

    /// <summary>末尾に <c>(syn)</c> を付けたメッセージを返し、ビルダーを空に戻す。</summary>
    public string Build()
    {
        _sb.Append("(syn)");
        var result = _sb.ToString();
        _sb.Clear();
        return result;
    }

    /// <summary>ロボットモデル読み込みの <c>scene</c> 指令を作る（<c>null</c> なら標準 <c>nao.rsg</c>、それ以外は異種タイプ）。</summary>
    public static string Scene(int? robotType) => robotType is { } type
        ? $"(scene rsg/agent/nao/nao_hetero.rsg {type})"
        : "(scene rsg/agent/nao/nao.rsg)";

    /// <summary>背番号とチーム名を登録する <c>init</c> 指令を作る。</summary>
    public static string Init(int unum, string teamName) => $"(init (unum {unum})(teamname {teamName}))";
}
