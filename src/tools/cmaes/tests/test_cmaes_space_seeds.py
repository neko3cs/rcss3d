import json
import random
from pathlib import Path

import pytest

from cmaes.seeds import initial_point
from cmaes.space import SPACES, Param, get_space

FIXTURES = Path(__file__).parent / "fixtures"
TASKS = ["walk", "kick", "getup"]


def test_unit_normalization_round_trip_and_clamp():
    p = Param("x", 0.5, 0.0, 2.0)
    assert p.to_unit(0.5) == 0.25
    assert p.from_unit(0.25) == 0.5
    assert p.to_unit(-5.0) == 0.0 and p.to_unit(9.0) == 1.0
    assert p.from_unit(-1.0) == 0.0 and p.from_unit(3.0) == 2.0


def test_param_rejects_bad_range_and_default():
    with pytest.raises(ValueError):
        Param("x", 0.0, 1.0, 1.0)
    with pytest.raises(ValueError):
        Param("x", 5.0, 0.0, 1.0)
    with pytest.raises(ValueError):
        Param("x", 0.0, float("nan"), 1.0)


@pytest.mark.parametrize("task", TASKS)
def test_defaults_encode_decode_round_trip(task):
    space = get_space(task)
    decoded = space.decode(space.encode(space.defaults()))
    for name, value in space.defaults().items():
        assert decoded[name] == pytest.approx(value)
    assert all(0.0 <= u <= 1.0 for u in space.encode(space.defaults()))


@pytest.mark.parametrize("task", TASKS)
def test_decode_clamps_out_of_range_units(task):
    space = get_space(task)
    low = space.decode([-3.0] * space.dim)
    high = space.decode([4.0] * space.dim)
    for p in space.params:
        assert low[p.name] == p.low and high[p.name] == p.high


def test_decode_rejects_wrong_length():
    with pytest.raises(ValueError):
        get_space("walk").decode([0.5])


@pytest.mark.parametrize("task", TASKS)
def test_json_round_trip(task, tmp_path):
    space = get_space(task)
    values = space.decode([0.3] * space.dim)
    path = tmp_path / "p.json"
    space.save_json(path, values)
    assert space.load_json(path) == pytest.approx(values)
    assert "\r" not in path.read_text(encoding="utf-8")


@pytest.mark.parametrize("task", TASKS)
def test_schema_matches_dotnet_dump(task):
    """.NET `--dump-default-params` の出力（fixtures）とキー・既定値が一致する（type 0）。"""
    dotnet = json.loads((FIXTURES / f"{task}.json").read_text(encoding="utf-8"))
    space = get_space(task)
    assert set(space.names) <= set(dotnet), sorted(set(space.names) - set(dotnet))
    for p in space.params:
        assert p.default == pytest.approx(dotnet[p.name], rel=1e-6, abs=1e-9), p.name


def test_json_rejects_unknown_and_non_numeric_keys():
    space = get_space("walk")
    with pytest.raises(ValueError, match="unknown"):
        space.parse_json('{"bogus": 1}')
    with pytest.raises(ValueError):
        space.parse_json('{"gain": "high"}')
    with pytest.raises(ValueError):
        space.parse_json('{"gain": true}')
    with pytest.raises(ValueError):
        space.parse_json("[1]")
    with pytest.raises(ValueError):
        space.parse_json('{"gain": NaN}')


def test_unknown_task():
    with pytest.raises(ValueError):
        get_space("dance")
    assert set(SPACES) == set(TASKS)


# ---- seeds ----------------------------------------------------------------------
@pytest.mark.parametrize("task", TASKS)
def test_seed_default_is_current_defaults(task):
    space = get_space(task)
    assert initial_point(space, "default") == pytest.approx(space.encode(space.defaults()))


@pytest.mark.parametrize("task", TASKS)
def test_seed_rough_is_range_center(task):
    space = get_space(task)
    assert initial_point(space, "rough") == [0.5] * space.dim


def test_seed_random_in_range_and_reproducible():
    space = get_space("kick")
    a = initial_point(space, "random", random.Random(7))
    b = initial_point(space, "random", random.Random(7))
    c = initial_point(space, "random", random.Random(8))
    assert a == b and a != c
    assert len(a) == space.dim and all(0.0 <= u <= 1.0 for u in a)


def test_seed_init_params_partial_json_overrides_default(tmp_path):
    space = get_space("walk")
    path = tmp_path / "init.json"
    path.write_text(json.dumps({"stepPeriod": 0.45, "gain": 0.2}), encoding="utf-8")
    x = initial_point(space, "rough", init_params=path)  # init-params が init-mode より優先
    by_name = dict(zip(space.names, x))
    assert by_name["stepPeriod"] == 1.0 and by_name["gain"] == 0.0
    default = dict(zip(space.names, space.encode(space.defaults())))
    assert by_name["stepHeight"] == pytest.approx(default["stepHeight"])


def test_seed_init_params_out_of_range_is_clamped_and_unknown_rejected(tmp_path):
    space = get_space("walk")
    path = tmp_path / "init.json"
    path.write_text('{"stepPeriod": 99}', encoding="utf-8")
    assert dict(zip(space.names, initial_point(space, init_params=path)))["stepPeriod"] == 1.0
    path.write_text('{"nope": 1}', encoding="utf-8")
    with pytest.raises(ValueError):
        initial_point(space, init_params=path)


def test_seed_unknown_mode():
    with pytest.raises(ValueError):
        initial_point(get_space("walk"), "weird")
