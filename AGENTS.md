# AGENTS.md

## Key References
- `docs/architecture.md` — 6-layer agent architecture (Runtime / Communication / Model / Decision / Skill / Control).
- `docs/specification.md` — RCSS3D communication protocol, joint specifications, state machines, and roadmap.
- Treat `docs/architecture.md` and `docs/specification.md` as the source of truth; if code diverges from them, treat it as a bug in the code.

## Commands
```bash
# Build & test .NET 11 agent
make agent-build
make agent-test

# Run .NET 11 agent against local rcssserver3d
make agent
make agent AGENT_ARGS="--unum 3 --team MyTeam"

# Python tools (CMA-ES + PPO/ONNX); `make` is the same as: uv run --project src/tools --group cmaes --group rl pytest src/tools
make tools-test

# Train a symmetry-aware PPO walk policy (needs `make server-fast`) and export it; run it in the agent with --walk-onnx
make rl-train RL_ARGS="--total-timesteps 200000 --export-onnx"
make agent AGENT_ARGS="--soccer --walk-onnx runs/rl/ppo/walk_policy.onnx"

# Start / stop rcssserver3d (Docker Compose)
make server
make stop
```

## Tacit Knowledge & Gotchas
- **.NET 11 SDK vs. system .NET 10 (verified with .NET 11.0.100 on macOS arm64)**: `/usr/local/share/dotnet/dotnet` is .NET 10 and the shell exports `DOTNET_ROOT=/usr/local/share/dotnet`. Plain `dotnet` commands and `DOTNET_ROOT ?=` fail on `net11.0`. Use `make agent*` targets, or invoke `DOTNET_ROOT=/opt/homebrew/opt/dotnet/libexec /opt/homebrew/bin/dotnet` directly.
- **`dotnet test` working directory**: `src/agents/Rcss3d.Agent.Tests` uses xUnit v3 / Microsoft.Testing.Platform configured in `src/agents/global.json`. Running `dotnet test` from the repo root ignores `global.json` and fails with a VSTest error; always run via `make agent-test` or from `src/agents/`.
- **Left/right joint axis symmetry**: 5 joints (`rlj2`, `rlj6`, `raj2`, `laj3`, `laj4`) have inverted rotation axes in `rcssserver3d`. Sign inversion is applied exclusively at the communication boundary (`src/agents/Rcss3d.Agent/Communication/JointSymmetry.cs`, verified by `src/agents/Rcss3d.Agent.Tests/ControlAndEffectorTests.cs`) — do not invert again in `Model`, `Skill`, or `Control`.
- **ONNX walk contract is defined twice**: `src/tools/rl/spec.py` (Python) and `OnnxWalkContract` / `OnnxWalkObservation` (.NET). `src/tools/rl/contract.json` is generated from `spec.py` (`python src/tools/rl/spec.py`) and both test suites check against it, so change all three together. The ONNX fixtures in `src/agents/Rcss3d.Agent.Tests/Fixtures/` are regenerated with `make rl-fixtures`.
- **`JointSymmetry` in Python**: the same 5-joint sign inversion is applied only in `src/tools/rl/agent_client.py`; `spec`/`env`/`symmetry` and `OnnxWalkSkill` work in logical coordinates. Left/right mirror (`mirror_observation`) is a signed permutation with no sign flip for same-named joints except `hj1` (verified by an FK test).
- **`torch.onnx.export(dynamo=False)`**: `export_onnx.py` uses the legacy TorchScript exporter (the default dynamo exporter needs extra setup); it emits a DeprecationWarning and may need migrating when a future torch removes it.
- **Sandboxed `dotnet` NuGet fallback**: Running `dotnet` without a writable `HOME` / `DOTNET_CLI_HOME` creates an untracked `.local/share/NuGet` directory in the repo root. Remove `.local/` if created and never commit it.
