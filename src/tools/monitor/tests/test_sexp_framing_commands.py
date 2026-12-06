import pytest

from monitor.commands import agent_command, ball_command, play_mode_command, time_command
from monitor.framing import FrameDecoder, encode_frame
from monitor.sexp import SExpError, parse, parse_all


def test_parse_nested_and_concatenated():
    assert parse("(a (b 1) c)") == ["a", ["b", "1"], "c"]
    assert parse_all("((time 0))(RDS 0 1)((nd(nd)))") == [
        [["time", "0"]],
        ["RDS", "0", "1"],
        [["nd", ["nd"]]],
    ]


def test_parse_ignores_whitespace_and_trailing_nul():
    assert parse_all("  (a\n\t1)\0 ") == [["a", "1"]]


@pytest.mark.parametrize("text", ["(a (b)", "a)"])
def test_parse_unbalanced_raises(text):
    with pytest.raises(SExpError):
        parse_all(text)


def test_parse_requires_single_expression():
    with pytest.raises(SExpError):
        parse("(a)(b)")


def test_encode_frame_is_big_endian_length_prefixed_utf8():
    assert encode_frame("(a)") == b"\x00\x00\x00\x03(a)"
    assert encode_frame("あ")[:4] == b"\x00\x00\x00\x03"


def test_decoder_handles_split_and_coalesced_frames():
    data = encode_frame("(one)") + encode_frame("(two)") + encode_frame("(three)")
    decoder = FrameDecoder()
    out = []
    for i in range(0, len(data), 3):  # 3 バイトずつ到着
        out += decoder.feed(data[i : i + 3])
    assert out == ["(one)", "(two)", "(three)"]


def test_decoder_waits_for_incomplete_payload():
    decoder = FrameDecoder()
    frame = encode_frame("(hello)")
    assert decoder.feed(frame[:-1]) == []
    assert decoder.feed(frame[-1:]) == ["(hello)"]


def test_decoder_rejects_absurd_length():
    with pytest.raises(ValueError):
        FrameDecoder().feed(b"\xff\xff\xff\xff")


def test_ball_command():
    assert ball_command((1, 2, 0.5), (0.1, 0, 0)) == "(ball (pos 1 2 0.5) (vel 0.1 0 0))"
    assert ball_command((0, 0, 0.042)) == "(ball (pos 0 0 0.042) (vel 0 0 0))"


def test_agent_command_pos_only_and_with_rot():
    assert agent_command(3, "Left", (-1, 2, 0.4)) == "(agent (unum 3) (team Left) (pos -1 2 0.4))"
    # 実機では (rot ..) が無視されるため、向き指定は (move x y z deg) で送る
    assert agent_command(3, "Right", (1, -2, 0.4), rot=180) == "(agent (unum 3) (team Right) (move 1 -2 0.4 180))"


@pytest.mark.parametrize(
    "call",
    [
        lambda: agent_command(1, "left", (0, 0, 0)),
        lambda: agent_command(0, "Left", (0, 0, 0)),
        lambda: agent_command(1, "Left", (0, 0)),
        lambda: ball_command((0, 0, 0, 0)),
        lambda: play_mode_command("Play On"),
        lambda: play_mode_command(""),
        lambda: ball_command((float("nan"), 0, 0)),
        lambda: ball_command((0, 0, 0), (float("inf"), 0, 0)),
        lambda: agent_command(1, "Left", (0, 0, 0), rot=float("-inf")),
    ],
)
def test_invalid_commands_rejected(call):
    with pytest.raises(ValueError):
        call()


def test_play_mode_command():
    assert play_mode_command("PlayOn") == "(playMode PlayOn)"
    assert play_mode_command("BeforeKickOff") == "(playMode BeforeKickOff)"


def test_time_command():
    assert time_command(0) == "(time 0)"
    assert time_command(12.5) == "(time 12.5)"
    for bad in (-1.0, float("nan"), float("inf")):
        with pytest.raises(ValueError):
            time_command(bad)
