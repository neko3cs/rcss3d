# AGENTS.md

## Key References
- `docs/architecture.md` — 6-layer agent architecture (Runtime / Communication / Model / Decision / Skill / Control).
- `docs/specification.md` — RCSS3D communication protocol, joint specifications, state machines, and roadmap.
- `third_party/` (gitignored) — Reference codebases (`FCPCodebase`, `magmaRelease`, `utaustinvilla3d`) for protocol details not fully covered in `docs/`.
- Treat `docs/architecture.md` and `docs/specification.md` as the source of truth; if code diverges from them, treat it as a bug in the code.

## Commands
```bash
# Build & test .NET 11 agent
make agent-build
make agent-test

# Run .NET 11 agent against local rcssserver3d
make agent
make agent AGENT_ARGS="--unum 3 --team MyTeam"

# Start / stop rcssserver3d (Docker Compose)
make server
make stop
```

## Tacit Knowledge & Gotchas
- **.NET 11 SDK vs. system .NET 10 (verified with .NET 11.0.100 on macOS arm64)**: `/usr/local/share/dotnet/dotnet` is .NET 10 and the shell exports `DOTNET_ROOT=/usr/local/share/dotnet`. Plain `dotnet` commands and `DOTNET_ROOT ?=` fail on `net11.0`. Use `make agent*` targets, or invoke `DOTNET_ROOT=/opt/homebrew/opt/dotnet/libexec /opt/homebrew/bin/dotnet` directly.
- **`dotnet test` working directory**: `src/agents/Rcss3d.Agent.Tests` uses MSTest 4 / Microsoft.Testing.Platform configured in `src/agents/global.json`. Running `dotnet test` from the repo root ignores `global.json` and fails with a VSTest error; always run via `make agent-test` or from `src/agents/`.
- **Left/right joint axis symmetry**: 5 joints (`rlj2`, `rlj6`, `raj2`, `laj3`, `laj4`) have inverted rotation axes in `rcssserver3d`. Sign inversion is applied exclusively at the communication boundary (`src/agents/Rcss3d.Agent/Communication/JointSymmetry.cs`, verified by `src/agents/Rcss3d.Agent.Tests/ControlAndEffectorTests.cs`) — do not invert again in `Model`, `Skill`, or `Control`.
- **Sandboxed `dotnet` NuGet fallback**: Running `dotnet` without a writable `HOME` / `DOTNET_CLI_HOME` creates an untracked `.local/share/NuGet` directory in the repo root. Remove `.local/` if created and never commit it.
