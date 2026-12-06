from pathlib import Path

import pytest

from cmaes.space import GETUP_SPACE, KICK_SPACE, WALK_SPACE

PRESETS_DIR = Path(__file__).resolve().parents[4] / "presets" / "cmaes"


@pytest.mark.parametrize(
    ("file_name", "space"),
    [("walk_type0.json", WALK_SPACE), ("kick_type0.json", KICK_SPACE), ("getup_type0.json", GETUP_SPACE)],
)
def test_learned_preset_loads_within_bounds(file_name, space):
    path = PRESETS_DIR / file_name
    assert path.is_file(), f"missing preset: {path}"

    values = space.load_json(path)

    assert values, "preset must override at least one parameter"
    for p in space.params:
        if p.name in values:
            assert p.low <= values[p.name] <= p.high, f"{p.name}={values[p.name]} outside [{p.low}, {p.high}]"
