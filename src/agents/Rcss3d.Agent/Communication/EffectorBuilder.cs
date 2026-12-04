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

    /// <summary>
    /// FatProxy（F-18、仕様 §1.9）の移動指令 <c>(proxy dash &lt;forward&gt; &lt;sideways&gt; &lt;turn&gt;)</c> を追加する。
    /// 前後・左右は最大速度に対する百分率 [−100, 100]、旋回は胴体基準の目標方向（deg、[−<see cref="ProxyMaxTurnDeg"/>, <see cref="ProxyMaxTurnDeg"/>]）
    /// へクランプし、非有限値は 0 に置き換える（FCP <c>Agent.fat_proxy_move</c>）。
    /// </summary>
    public EffectorBuilder AddProxyDash(double forward, double sideways, double turnDeg)
    {
        var f = ClampFinite(forward, -ProxyMaxDash, ProxyMaxDash);
        var s = ClampFinite(sideways, -ProxyMaxDash, ProxyMaxDash);
        var t = ClampFinite(turnDeg, -ProxyMaxTurnDeg, ProxyMaxTurnDeg);
        _sb.Append(CultureInfo.InvariantCulture, $"(proxy dash {f:0.##} {s:0.##} {t:0.##})");
        return this;
    }

    /// <summary>
    /// FatProxy のキック指令 <c>(proxy kick &lt;power&gt; &lt;dir&gt; &lt;elev&gt;)</c> を追加する。強さは [0, 10]、方向は胴体基準の水平角（deg、
    /// (−180, 180] に正規化）、仰角は [0, 70] deg にクランプし、非有限値は 0 に置き換える（FCP <c>Agent.fat_proxy_kick</c>）。
    /// </summary>
    public EffectorBuilder AddProxyKick(double power, double directionDeg, double elevationDeg)
    {
        var p = ClampFinite(power, 0.0, ProxyMaxKickPower);
        var d = ClampFinite(Pose3D.NormalizeDeg(double.IsFinite(directionDeg) ? directionDeg : 0.0), -180.0, 180.0);
        var e = ClampFinite(elevationDeg, 0.0, ProxyMaxKickElevationDeg);
        _sb.Append(CultureInfo.InvariantCulture, $"(proxy kick {p:0.##} {d:0.##} {e:0.##})");
        return this;
    }

    /// <summary>FatProxy の前後・左右指令の最大値（%）。</summary>
    public const double ProxyMaxDash = 100.0;

    /// <summary>FatProxy の旋回指令の最大値（deg）。</summary>
    public const double ProxyMaxTurnDeg = 60.0;

    /// <summary>FatProxy のキックの最大強さ。</summary>
    public const double ProxyMaxKickPower = 10.0;

    /// <summary>FatProxy のキックの最大仰角（deg）。</summary>
    public const double ProxyMaxKickElevationDeg = 70.0;

    /// <summary>
    /// 非有限値を 0 にして [<paramref name="min"/>, <paramref name="max"/>] へクランプし、出力桁（小数 2 桁）に丸める。
    /// <c>+ 0.0</c> で <c>-0</c> を 0 にし <c>"-0"</c> の出力を防ぐ。
    /// </summary>
    private static double ClampFinite(double value, double min, double max) =>
        Math.Round(Math.Clamp(double.IsFinite(value) ? value : 0.0, min, max), 2) + 0.0;

    /// <summary>末尾に <c>(syn)</c> を付けたメッセージを返し、ビルダーを空に戻す。</summary>
    public string Build()
    {
        _sb.Append("(syn)");
        var result = _sb.ToString();
        _sb.Clear();
        return result;
    }

    /// <summary>ロボットモデル読み込みの <c>scene</c> 指令に同期通知を付ける（<c>null</c> なら標準 <c>nao.rsg</c>、それ以外は異種タイプ）。</summary>
    public static string Scene(int? robotType) => robotType is { } type
        ? $"(scene rsg/agent/nao/nao_hetero.rsg {type})(syn)"
        : "(scene rsg/agent/nao/nao.rsg)(syn)";

    /// <summary>背番号とチーム名を登録する <c>init</c> 指令に同期通知を付ける。</summary>
    public static string Init(int unum, string teamName) => $"(init (unum {unum})(teamname {teamName}))(syn)";
}
