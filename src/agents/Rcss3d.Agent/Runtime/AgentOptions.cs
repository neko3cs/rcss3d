using System.Globalization;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Runtime;

/// <summary>コマンドライン引数から得るエージェントの起動オプション。</summary>
public sealed record AgentOptions
{
    /// <summary>rcssserver3d のホスト。</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>rcssserver3d のエージェント用 TCP ポート。</summary>
    public int Port { get; init; } = 3100;

    /// <summary>チーム名（空白・括弧を含まない印字可能 ASCII）。</summary>
    public string TeamName { get; init; } = "FC-neko3cs";

    /// <summary>背番号（1〜11）。</summary>
    public int Unum { get; init; } = 2;

    /// <summary>NAO 異種タイプ 0〜4。<c>null</c> なら標準の <c>nao.rsg</c> シーン。</summary>
    public int? RobotType { get; init; }

    /// <summary>beam 先 x（m、自チーム基準。自陣のみのため 0 以下）。</summary>
    public double BeamX { get; init; } = -2.0;

    /// <summary>beam 先 y（m、自チーム基準）。</summary>
    public double BeamY { get; init; }

    /// <summary>beam 時の向き（deg）。</summary>
    public double BeamRotation { get; init; }

    /// <summary>RoboViz デバッグ描画を送信するか（<c>--no-draw</c> で無効）。</summary>
    public bool Draw { get; init; } = true;

    /// <summary>RoboViz のホスト。</summary>
    public string DrawHost { get; init; } = "127.0.0.1";

    /// <summary>RoboViz の UDP ポート。</summary>
    public int DrawPort { get; init; } = 32769;

    /// <summary>診断用の転倒方向（<c>front</c>/<c>back</c>/<c>left</c>/<c>right</c>）。<c>null</c> なら無効。</summary>
    public string? FallTest { get; init; }

    /// <summary>ボール追従・探索の首振り（F-10、<c>--head-track</c>）をボディスキルの首目標に上書きするか。</summary>
    public bool HeadTrack { get; init; }

    /// <summary>直立中に IK 歩行（F-11、<c>--walk</c>）する指令（各成分 [-1, 1] の速度比）。<c>null</c> なら従来どおり手を振る。</summary>
    public WalkCommand? Walk { get; init; }

    /// <summary>
    /// 1 対 1 サッカー（F-12/F-16、<c>--soccer</c>）の意思決定器を使うか。有効時はボール追従の首振りも自動で有効になる。
    /// </summary>
    public bool Soccer { get; init; }

    /// <summary>
    /// FatProxy（F-18、<c>--fat-proxy</c>）経由で動かすか。有効時は関節速度の代わりに意思決定の歩行・キックを
    /// <c>(proxy dash ...)</c>・<c>(proxy kick ...)</c> として送る。
    /// </summary>
    public bool FatProxy { get; init; }

    /// <summary>
    /// キック試験（<c>--kick-test</c>）で 1 回だけ蹴るキックの種類（<c>basic</c>/<c>power-shot</c>/<c>pass</c>）。<c>null</c> なら無効。
    /// 直立が安定したらその場で 1 回蹴り、それ以外は中腰で立ち続ける（CMA-ES のキック評価用）。
    /// </summary>
    public KickKind? KickTest { get; init; }

    /// <summary>歩行パラメータ JSON のパス（<c>--walk-params</c>）。<c>null</c> なら既定値。</summary>
    public string? WalkParamsPath { get; init; }

    /// <summary>
    /// 学習済み歩行方策 ONNX のパス（<c>--walk-onnx</c>）。指定すると IK 歩行（<c>WalkSkill</c>）の代わりに <c>OnnxWalkSkill</c> を使う。
    /// <c>--walk</c> または <c>--soccer</c> と併用する。<c>null</c> なら従来どおり IK 歩行。
    /// </summary>
    public string? WalkOnnxPath { get; init; }

    /// <summary>キックパラメータ JSON のパス（<c>--kick-params</c>）。<c>null</c> なら既定値。</summary>
    public string? KickParamsPath { get; init; }

    /// <summary>起き上がりパラメータ JSON のパス（<c>--getup-params</c>）。<c>null</c> なら既定値。</summary>
    public string? GetUpParamsPath { get; init; }

    /// <summary>戦術パラメータ JSON のパス（<c>--tactics-params</c>）。<c>null</c> なら既定値。</summary>
    public string? TacticsParamsPath { get; init; }

    /// <summary>既定パラメータを JSON で標準出力へ書き出して終了する対象（<c>walk</c>/<c>kick</c>/<c>getup</c>/<c>tactics</c>）。<c>null</c> なら通常起動。</summary>
    public string? DumpDefaultParams { get; init; }

    /// <summary>使い方の表示文字列。</summary>
    public const string Usage =
        "Usage: Rcss3d.Agent [--host <host>] [--port <port>] [--team <name>] [--unum <1-11>] [--type <0-4>] [--beam <x> <y> <rot>] [--no-draw] [--draw-host <host>] [--draw-port <port>] [--fall-test <front|back|left|right>] [--kick-test <basic|power-shot|pass>] [--head-track] [--walk <forward> <sideways> <turn>] [--soccer] [--fat-proxy] [--walk-params <path>] [--walk-onnx <path>] [--kick-params <path>] [--getup-params <path>] [--tactics-params <path>] [--dump-default-params <walk|kick|getup|tactics>]";

    /// <summary>コマンドライン引数を解析する。</summary>
    /// <exception cref="ArgumentException">未知のオプション、値の欠落、または範囲外・不正な値。</exception>
    public static AgentOptions Parse(IReadOnlyList<string> args)
    {
        var options = new AgentOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Next() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}.");
            options = args[i] switch
            {
                "--host" => options with { Host = Next() },
                "--port" => options with { Port = ParseInt(Next(), 1, 65535, "--port") },
                "--team" => options with { TeamName = ValidateTeam(Next()) },
                "--unum" => options with { Unum = ParseInt(Next(), 1, 11, "--unum") },
                "--type" => options with { RobotType = ParseInt(Next(), 0, 4, "--type") },
                "--beam" => options with { BeamX = ParseBeamX(Next()), BeamY = ParseFiniteDouble(Next(), "--beam y"), BeamRotation = ParseFiniteDouble(Next(), "--beam rot") },
                "--no-draw" => options with { Draw = false },
                "--draw-host" => options with { DrawHost = ValidateHost(Next(), "--draw-host") },
                "--draw-port" => options with { DrawPort = ParseInt(Next(), 1, 65535, "--draw-port") },
                "--fall-test" => options with { FallTest = ValidateFallTest(Next()) },
                "--kick-test" => options with { KickTest = ParseKickTest(Next()) },
                "--head-track" => options with { HeadTrack = true },
                "--soccer" => options with { Soccer = true },
                "--fat-proxy" => options with { FatProxy = true },
                "--walk-params" => options with { WalkParamsPath = ValidatePath(Next(), "--walk-params") },
                "--walk-onnx" => options with { WalkOnnxPath = ValidatePath(Next(), "--walk-onnx") },
                "--kick-params" => options with { KickParamsPath = ValidatePath(Next(), "--kick-params") },
                "--getup-params" => options with { GetUpParamsPath = ValidatePath(Next(), "--getup-params") },
                "--tactics-params" => options with { TacticsParamsPath = ValidatePath(Next(), "--tactics-params") },
                "--dump-default-params" => options with { DumpDefaultParams = ValidateDumpTarget(Next()) },
                "--walk" => options with
                {
                    Walk = new WalkCommand(ParseUnit(Next(), "--walk forward"), ParseUnit(Next(), "--walk sideways"), ParseUnit(Next(), "--walk turn")),
                },
                _ => throw new ArgumentException($"Unknown option '{args[i]}'."),
            };
        }
        return ValidateCombination(options);
    }

    /// <summary>
    /// オプション間の整合性を検証する（<c>--kick-test</c> は他の行動モードと併用できず、<c>--walk-onnx</c> は歩行を使うモードでのみ
    /// 意味があり、FatProxy とは併用できない）。
    /// </summary>
    private static AgentOptions ValidateCombination(AgentOptions options)
    {
        if (options.KickTest is not null && (options.Soccer || options.FatProxy || options.Walk is not null || options.FallTest is not null))
        {
            throw new ArgumentException("--kick-test cannot be combined with --soccer, --fat-proxy, --walk, or --fall-test.");
        }
        if (options.WalkOnnxPath is null)
        {
            return options;
        }
        if (options.Walk is null && !options.Soccer)
        {
            throw new ArgumentException("--walk-onnx requires --walk or --soccer.");
        }
        return options.FatProxy
            ? throw new ArgumentException("--walk-onnx cannot be combined with --fat-proxy (it needs joint control).")
            : options;
    }

    /// <summary>[<paramref name="min"/>, <paramref name="max"/>] の整数として解析する。</summary>
    private static int ParseInt(string text, int min, int max, string name) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
            ? v
            : throw new ArgumentException($"{name} must be an integer in [{min}, {max}].");

    /// <summary>beam の x を解析する（自陣のみ許可するため 0 以下）。</summary>
    private static double ParseBeamX(string text)
    {
        var x = ParseFiniteDouble(text, "--beam x");
        return x <= 0.0
            ? x
            : throw new ArgumentException("--beam x must be <= 0 (own half only).");
    }

    /// <summary>有限の実数として解析する。</summary>
    private static double ParseFiniteDouble(string text, string name) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v
            : throw new ArgumentException($"{name} must be a finite number (got '{text}').");

    /// <summary>[-1, 1] の有限の実数（歩行の速度比）として解析する。</summary>
    private static double ParseUnit(string text, string name)
    {
        var v = ParseFiniteDouble(text, name);
        return v is >= -1.0 and <= 1.0
            ? v
            : throw new ArgumentException($"{name} must be in [-1, 1] (got '{text}').");
    }

    /// <summary>パスが空白のみでないことを検証する。</summary>
    private static string ValidatePath(string path, string name) =>
        !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException($"{name} must not be empty.");

    /// <summary>書き出し対象が walk/kick/getup/tactics のいずれかかを検証する。</summary>
    private static string ValidateDumpTarget(string target) => target is "walk" or "kick" or "getup" or "tactics"
        ? target
        : throw new ArgumentException("--dump-default-params must be one of: walk, kick, getup, tactics.");

    /// <summary>ホスト名が空白のみでないことを検証する。</summary>
    private static string ValidateHost(string host, string name) =>
        !string.IsNullOrWhiteSpace(host) ? host : throw new ArgumentException($"{name} must not be empty.");

    /// <summary>チーム名が S 式に埋め込める文字（空白・括弧なしの印字可能 ASCII）だけかを検証する。</summary>
    private static string ValidateTeam(string name) =>
        name.Length > 0 && name.All(c => c is > ' ' and <= '~' and not '(' and not ')')
            ? name
            : throw new ArgumentException("--team must be non-empty printable ASCII without spaces or parentheses.");

    /// <summary>キック試験の種類（<c>basic</c>/<c>power-shot</c>/<c>pass</c>）を解析する。</summary>
    private static KickKind ParseKickTest(string kind) => kind switch
    {
        "basic" => KickKind.Basic,
        "power-shot" => KickKind.PowerShot,
        "pass" => KickKind.Pass,
        _ => throw new ArgumentException("--kick-test must be one of: basic, power-shot, pass."),
    };

    /// <summary>転倒試験の方向が front/back/left/right のいずれかかを検証する。</summary>
    private static string ValidateFallTest(string dir) => dir is "front" or "back" or "left" or "right"
        ? dir
        : throw new ArgumentException("--fall-test must be one of: front, back, left, right.");
}
