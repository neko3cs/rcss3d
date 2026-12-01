using System.Net.Sockets;
using System.Runtime.InteropServices;
using Rcss3d.Agent.Decision;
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
var runtime = new AgentRuntime(options, new WaveDecisionMaker(), log);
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
