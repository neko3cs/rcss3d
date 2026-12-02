import json

import pytest

from benchmark.team_spec import (
    DEFAULT_HETERO_TYPES,
    TeamSpec,
    load_benchmark_preset,
    load_team_preset,
    parse_args_text,
    select_unums,
)


def test_dotnet_mode_builds_player_command_and_hetero_types(tmp_path):
    spec = TeamSpec(
        name="Candidate",
        agent_cmd=("dotnet", "past/Rcss3d.Agent.dll"),
        extra_args=("--tactics-params", "best.json"),
    )
    cmd_11 = spec.build_player_command(host="127.0.0.1", port=3100, unum=6, players_per_team=11, team_name="BenchLeft")
    assert cmd_11[:2] == ["dotnet", "past/Rcss3d.Agent.dll"]
    assert "--team" in cmd_11 and cmd_11[cmd_11.index("--team") + 1] == "BenchLeft"
    assert "--type" in cmd_11 and cmd_11[cmd_11.index("--type") + 1] == str(DEFAULT_HETERO_TYPES[5])
    assert cmd_11[-2:] == ["--tactics-params", "best.json"]

    cmd_3 = spec.build_player_command(host="127.0.0.1", port=3100, unum=2, players_per_team=3)
    assert "--type" not in cmd_3


def test_command_and_launch_script_modes_expand_placeholders():
    ext = TeamSpec(
        name="ExternalTeam",
        mode="command",
        agent_cmd=("/opt/fcp/run_player.py", "--host", "{host}", "--port", "{port}", "--team", "{team}", "-u", "{unum}", "-t", "{type}"),
    )
    cmd = ext.build_player_command(host="127.0.0.1", port=3100, unum=10, players_per_team=11, team_name="BenchRight")
    assert cmd == ["/opt/fcp/run_player.py", "--host", "127.0.0.1", "--port", "3100", "--team", "BenchRight", "-u", "10", "-t", "3"]

    launcher = TeamSpec(
        name="UTTeam",
        mode="launch_script",
        agent_cmd=("/opt/ut/start.sh", "{host}", "{port}", "{team}", "{players}"),
    )
    assert launcher.build_launch_script_command(host="127.0.0.1", port=3100, players_per_team=11, team_name="BenchRight") == [
        "/opt/ut/start.sh",
        "127.0.0.1",
        "3100",
        "BenchRight",
        "11",
    ]


def test_team_spec_validation_rejects_invalid_inputs():
    with pytest.raises(ValueError):
        TeamSpec(name="Bad Name")
    with pytest.raises(ValueError):
        TeamSpec(name="Team", mode="unknown")
    with pytest.raises(ValueError):
        TeamSpec(name="Ext", mode="command")
    with pytest.raises(ValueError):
        TeamSpec(name="Ext", mode="launch_script")
    with pytest.raises(ValueError):
        TeamSpec(name="Team", robot_types=(0, 5))


def test_select_unums_and_parse_args_text():
    assert select_unums(1) == (10,)
    assert select_unums(3) == (10, 7, 1)
    assert select_unums(11) == tuple(range(1, 12))
    assert parse_args_text("--tactics-params 'a b.json' --fat-proxy") == ("--tactics-params", "a b.json", "--fat-proxy")
    assert parse_args_text("") == ()


def test_preset_json_loading(tmp_path):
    team_file = tmp_path / "team.json"
    team_file.write_text(json.dumps({"name": "NewPolicy", "extra_args": "--walk-onnx walk.onnx"}), encoding="utf-8")
    loaded = load_team_preset(team_file)
    assert loaded.name == "NewPolicy" and loaded.extra_args == ("--walk-onnx", "walk.onnx")

    bench_file = tmp_path / "bench.json"
    bench_file.write_text(
        json.dumps({
            "matches": 4,
            "players": 5,
            "half_duration_s": 60,
            "left": {"name": "A", "extra_args": ["--tactics-params", "a.json"]},
            "right": {"name": "B", "mode": "command", "agent_cmd": ["bin/opp", "{team}", "{unum}"]},
        }),
        encoding="utf-8",
    )
    a, b, overrides = load_benchmark_preset(bench_file)
    assert a.name == "A" and a.extra_args == ("--tactics-params", "a.json")
    assert b.name == "B" and b.mode == "command"
    assert overrides == {"matches": 4, "players": 5, "half_duration_s": 60}


def test_preset_json_rejects_unknown_keys(tmp_path):
    typo_file = tmp_path / "typo.json"
    typo_file.write_text(
        json.dumps({"half_duration": 60, "left": {"name": "A"}, "right": {"name": "B"}}),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="half_duration"):
        load_benchmark_preset(typo_file)

    team_typo_file = tmp_path / "team_typo.json"
    team_typo_file.write_text(
        json.dumps({"left": {"name": "A", "extra_arg": "--fat-proxy"}, "right": {"name": "B"}}),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="extra_arg"):
        load_benchmark_preset(team_typo_file)

    team_file = tmp_path / "team.json"
    team_file.write_text(json.dumps({"name": "A", "robot_type": [0]}), encoding="utf-8")
    with pytest.raises(ValueError, match="robot_type"):
        load_team_preset(team_file)
