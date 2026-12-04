import json

import pytest

from tactics.space import TACTICS_SPACE as S

EXPECTED = {
    "defenderBaseXOffset": (0.0, -3.0, 3.0), "supporterBaseXOffset": (0.0, -3.0, 3.0),
    "forwardBaseXOffset": (0.0, -3.0, 3.0), "defenderShiftX": (0.5, 0.0, 1.2),
    "defenderShiftY": (0.35, 0.0, 1.0), "supporterShiftX": (0.65, 0.0, 1.2),
    "supporterShiftY": (0.45, 0.0, 1.0), "forwardShiftX": (0.8, 0.0, 1.2),
    "forwardShiftY": (0.4, 0.0, 1.0), "goalkeeperShiftY": (0.1, 0.0, 0.5),
    "fallenPenalty": (3.0, 0.0, 10.0), "laneBlockRadius": (0.8, 0.2, 2.5),
    "shotBlockCheckDistance": (4.0, 1.0, 12.0), "passMinDistance": (1.5, 0.5, 5.0),
    "passMaxDistance": (8.0, 3.0, 15.0), "passMinAdvance": (1.0, -2.0, 5.0),
    "shootMaxDistance": (8.0, 2.0, 20.0), "dribbleLookAhead": (2.0, 0.5, 6.0),
}


def test_keys_defaults_bounds():
    assert S.dim == 18
    assert S.names == list(EXPECTED)
    for p in S.params:
        assert (p.default, p.low, p.high) == EXPECTED[p.name]
    assert S.defaults() == {k: v[0] for k, v in EXPECTED.items()}


def test_encode_decode_roundtrip():
    unit = S.encode(S.defaults())
    assert all(0.0 <= u <= 1.0 for u in unit)
    assert S.decode(unit) == pytest.approx(S.defaults())


def test_decode_clamps():
    low = S.decode([-5.0] * S.dim)
    high = S.decode([9.0] * S.dim)
    assert low["defenderBaseXOffset"] == -3.0 and high["defenderBaseXOffset"] == 3.0
    assert high["passMaxDistance"] == 15.0


def test_decode_enforces_pass_distance_order():
    unit = S.encode(S.defaults())
    i, j = S.names.index("passMinDistance"), S.names.index("passMaxDistance")
    unit[i], unit[j] = 1.0, 0.0  # min=5.0, max=3.0
    values = S.decode(unit)
    assert values["passMinDistance"] < values["passMaxDistance"]
    S.validate_params(values)


def test_validate_rejects_bad_input():
    with pytest.raises(ValueError, match="unknown"):
        S.validate_params({"nope": 1.0})
    with pytest.raises(ValueError, match="outside"):
        S.validate_params({"defenderShiftX": 2.0})
    with pytest.raises(ValueError, match="finite"):
        S.validate_params({"defenderShiftX": float("nan")})
    with pytest.raises(ValueError, match="less than"):
        S.validate_params({"passMinDistance": 4.0, "passMaxDistance": 3.5})


def test_json_roundtrip(tmp_path):
    path = tmp_path / "sub" / "p.json"
    params = {**S.defaults(), "forwardShiftX": 1.1}
    S.save_params(path, params)
    assert "\r" not in path.read_text()
    assert S.load_params(path) == params
    path.write_text(json.dumps([1]))
    with pytest.raises(ValueError):
        S.load_params(path)


def test_initial_unit(tmp_path):
    assert S.initial_unit("default", 1) == S.encode(S.defaults())
    a, b = S.initial_unit("random", 3), S.initial_unit("random", 3)
    assert a == b and a != S.initial_unit("random", 4) and len(a) == S.dim
    path = tmp_path / "i.json"
    path.write_text(json.dumps({"fallenPenalty": 10.0}))
    unit = S.initial_unit("random", 1, path)
    assert unit[S.names.index("fallenPenalty")] == 1.0
    assert S.decode(unit)["shootMaxDistance"] == pytest.approx(8.0)
    assert S.decode(unit)["dribbleLookAhead"] == pytest.approx(2.0)
    with pytest.raises(ValueError):
        S.initial_unit("bogus", 1)
