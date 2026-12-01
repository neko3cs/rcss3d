using System.Net.Sockets;
using System.Runtime.InteropServices;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;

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

using var cts = new CancellationTokenSource();
void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    cts.Cancel();
}
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

var log = Console.Out;
using var drawer = CreateDrawer(options, log);
var decisionMaker = new BasicDecisionMaker(RobotType.Nao(options.RobotType ?? 0), options.FallTest);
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
