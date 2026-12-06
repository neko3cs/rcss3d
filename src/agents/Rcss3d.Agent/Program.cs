using System.Net.Sockets;
using System.Runtime.InteropServices;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

// エントリポイント: 引数解析 → シグナル登録 → AgentRuntime 実行。終了コードは 0=正常, 1=接続エラー, 2=引数エラー。
AgentOptions options;
try
{
    options = AgentOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(AgentOptions.Usage);
    return 2;
}

SkillTuning tuning;
TacticsParameters tactics;
OnnxWalkSkill? onnxWalk = null;
try
{
    var typeId = options.RobotType ?? 0;
    if (options.DumpDefaultParams is { } dump)
    {
        Console.Out.WriteLine(dump switch
        {
            "walk" => SkillParameterFiles.ToJson(WalkParameters.ForRobotType(typeId)),
            "kick" => SkillParameterFiles.ToJson(KickParameters.ForRobotType(typeId)),
            "tactics" => SkillParameterFiles.ToJson(TacticsParameters.Default),
            _ => SkillParameterFiles.ToJson(new GetUpParameters()),
        });
        return 0;
    }
    var walkParams = options.WalkParamsPath is { } walkPath ? SkillParameterFiles.Load(walkPath, WalkParameters.ForRobotType(typeId)) : null;
    // 残差方策（ONNX メタデータ base_mode = ik_walk）のベース IK 歩行。--walk-params があればそのパラメータを使う（通常の方策では使われない）。
    onnxWalk = options.WalkOnnxPath is { } onnxPath
        ? OnnxWalkSkill.Load(onnxPath, new WalkSkill(walkParams ?? WalkParameters.ForRobotType(typeId)))
        : null;
    tuning = new SkillTuning(
        walkParams,
        options.KickParamsPath is { } kickPath ? SkillParameterFiles.Load(kickPath, KickParameters.ForRobotType(typeId)) : null,
        options.GetUpParamsPath is { } getUpPath ? SkillParameterFiles.Load(getUpPath, new GetUpParameters()) : null,
        onnxWalk);
    tactics = options.TacticsParamsPath is { } tacticsPath
        ? SkillParameterFiles.Load(tacticsPath, TacticsParameters.Default)
        : TacticsParameters.Default;
}
catch (Exception ex) when (ex is SkillParameterException or OnnxWalkException)
{
    onnxWalk?.Dispose();
    Console.Error.WriteLine(ex.Message);
    return 2;
}
// 終了時（正常停止・接続エラー）に ONNX 推論セッションを解放する。
using var onnxWalkLifetime = onnxWalk;

using var cts = new CancellationTokenSource();
// SIGINT/SIGTERM でプロセス即時終了を抑止し、キャンセル経由で制御ループを正常停止させる。
void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    cts.Cancel();
}
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

var log = Console.Out;
using var drawer = CreateDrawer(options, log);
var robotType = RobotType.Nao(options.RobotType ?? 0);
IDecisionMaker decisionMaker;
if (options.Soccer)
{
    // サッカーではボールを追い続ける必要があるため、--head-track 未指定でも首振りを有効にする。
    options = options with { HeadTrack = true };
    if (!args.Contains("--beam"))
    {
        // --beam 未指定ならフォーメーション（F-13）のキックオフ配置へ beam する。
        var home = Formation.KickOffPosition(options.Unum);
        options = options with { BeamX = home.X, BeamY = home.Y, BeamRotation = 0.0 };
    }
    decisionMaker = new SoccerDecisionMaker(robotType, unum: options.Unum, tuning: tuning, tactics: tactics);
}
else
{
    decisionMaker = new BasicDecisionMaker(robotType, options.FallTest, options.Walk, tuning, options.KickTest);
}
var runtime = new AgentRuntime(options, decisionMaker, log, drawer);
try
{
    await runtime.RunAsync(cts.Token);
    return 0;
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    log.WriteLine($"Stopped after {runtime.Cycles} cycles.");
    return 0;
}
catch (Exception ex) when (ex is SocketException or EndOfStreamException or IOException or InvalidDataException)
{
    Console.Error.WriteLine($"Connection error after {runtime.Cycles} cycles: {ex.Message}");
    return 1;
}

// RoboViz 描画器を生成する。描画無効時やソケット生成失敗時は何もしない NullRoboVizDrawer にフォールバックする。
static IRoboVizDrawer CreateDrawer(AgentOptions options, TextWriter log)
{
    if (!options.Draw)
    {
        return NullRoboVizDrawer.Instance;
    }
    try
    {
        var drawer = new RoboVizDrawer(options.DrawHost, options.DrawPort);
        log.WriteLine($"RoboViz drawing enabled ({options.DrawHost}:{options.DrawPort}).");
        return drawer;
    }
    catch (SocketException ex)
    {
        log.WriteLine($"Warning: RoboViz drawing disabled ({ex.Message}).");
        return NullRoboVizDrawer.Instance;
    }
}
