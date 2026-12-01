using System.Globalization;

namespace Rcss3d.Agent.Runtime;

public sealed record AgentOptions
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 3100;

    public string TeamName { get; init; } = "FC-neko3cs";

    public int Unum { get; init; } = 2;

    /// <summary>Hetero NAO type 0–4, or <c>null</c> for the standard <c>nao.rsg</c> scene.</summary>
    public int? RobotType { get; init; }

    public double BeamX { get; init; } = -2.0;

    public double BeamY { get; init; }

    public double BeamRotation { get; init; }

    /// <summary>Send RoboViz debug drawings (disable with <c>--no-draw</c>).</summary>
    public bool Draw { get; init; } = true;

    public string DrawHost { get; init; } = "127.0.0.1";

    public int DrawPort { get; init; } = 32769;

    /// <summary>Optional diagnostic fall direction (<c>front</c>/<c>back</c>/<c>left</c>/<c>right</c>).</summary>
    public string? FallTest { get; init; }

    public const string Usage =
        "Usage: Rcss3d.Agent [--host <host>] [--port <port>] [--team <name>] [--unum <1-11>] [--type <0-4>] [--beam <x> <y> <rot>] [--no-draw] [--draw-host <host>] [--draw-port <port>] [--fall-test <front|back|left|right>]";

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
                _ => throw new ArgumentException($"Unknown option '{args[i]}'."),
            };
        }
        return options;
    }

    private static int ParseInt(string text, int min, int max, string name) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
            ? v
            : throw new ArgumentException($"{name} must be an integer in [{min}, {max}].");

    private static double ParseBeamX(string text)
    {
        var x = ParseFiniteDouble(text, "--beam x");
        return x <= 0.0
            ? x
            : throw new ArgumentException("--beam x must be <= 0 (own half only).");
    }

    private static double ParseFiniteDouble(string text, string name) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v
            : throw new ArgumentException($"{name} must be a finite number (got '{text}').");

    private static string ValidateHost(string host, string name) =>
        !string.IsNullOrWhiteSpace(host) ? host : throw new ArgumentException($"{name} must not be empty.");

    private static string ValidateTeam(string name) =>
        name.Length > 0 && name.All(c => c is > ' ' and <= '~' and not '(' and not ')')
            ? name
            : throw new ArgumentException("--team must be non-empty printable ASCII without spaces or parentheses.");

    private static string ValidateFallTest(string dir) => dir is "front" or "back" or "left" or "right"
        ? dir
        : throw new ArgumentException("--fall-test must be one of: front, back, left, right.");
}
