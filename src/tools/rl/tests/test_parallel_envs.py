"""並列学習（`FastServerPool` と `train_ppo --num-envs / --spawn-servers`）をサーバー・Docker なしで検証する。"""

import subprocess

import pytest
from stable_baselines3.common.vec_env import SubprocVecEnv

from rl.server_pool import FastServerPool
from rl.tests.conftest import RandomObsEnv
from rl.train_ppo import _make_worker_env, build_parser, main, make_vec_env

QUICK = ["--total-timesteps", "64", "--n-steps", "32", "--batch-size", "32"]


def random_env_builder(args):
    """`SubprocVecEnv`（spawn）のワーカーへ pickle で渡すため、トップレベルに置く偽環境ファクトリ。"""
    return RandomObsEnv()


class FakeDocker:
    """docker コマンドを記録し、`fail_on` 番目の `run` で失敗する runner。"""

    def __init__(self, fail_on=None):
        self.calls, self.fail_on, self._runs = [], fail_on, 0

    def __call__(self, cmd):
        self.calls.append(cmd)
        if "run" in cmd:
            self._runs += 1
            if self._runs == self.fail_on:
                raise subprocess.CalledProcessError(125, cmd, stderr="port is already allocated")
        return subprocess.CompletedProcess(cmd, 0)

    def removed(self):
        return [cmd[-1] for cmd in self.calls if cmd[-3:-1] == ["rm", "-f"]]


def make_pool(tmp_path, count=2, **kwargs):
    script = tmp_path / "fast.rb"
    script.write_text("# fast\n")
    kwargs.setdefault("runner", FakeDocker())
    kwargs.setdefault("waiter", lambda host, port, timeout: None)
    return FastServerPool(count, 3110, 3210, fast_script=script, **kwargs)


def test_endpoints_and_run_command_offset_ports_and_mount_the_fast_script(tmp_path):
    pool = make_pool(tmp_path, count=3, docker_cmd=("wsl", "docker"), image="img:tag")
    assert pool.endpoints == [(3110, 3210), (3111, 3211), (3112, 3212)]
    cmd = pool.build_run_command(2)
    assert cmd[:6] == ["wsl", "docker", "run", "--rm", "-d", "--name"] and cmd[6] == "rcss3d-rl-2"
    assert cmd[cmd.index("-p") + 1] == "3112:3100" and "3212:3200" in cmd
    assert cmd[cmd.index("-v") + 1] == f"{(tmp_path / 'fast.rb').resolve()}:/usr/local/share/rcssserver3d/rcssserver3d.rb:ro"
    assert cmd[-1] == "img:tag"


def test_pool_waits_for_every_port_and_removes_all_containers_on_exit(tmp_path):
    docker, waited = FakeDocker(), []
    with make_pool(tmp_path, runner=docker, waiter=lambda host, port, timeout: waited.append((host, port))) as pool:
        assert sum("run" in cmd for cmd in docker.calls) == 2
        assert sorted(port for _, port in waited) == [3110, 3111, 3210, 3211]
        assert docker.removed() == ["rcss3d-rl-0", "rcss3d-rl-1"]  # 起動前の残骸掃除のみ
    assert docker.removed()[2:] == ["rcss3d-rl-0", "rcss3d-rl-1"]
    pool.close()
    assert len(docker.removed()) == 4  # 2 回目の close は何もしない


def test_close_keeps_removing_containers_even_if_one_removal_fails(tmp_path):
    class FlakyRemove(FakeDocker):
        def __call__(self, cmd):
            result = super().__call__(cmd)
            if cmd[-1] == "rcss3d-rl-0" and len(self.calls) > 4:
                raise subprocess.CalledProcessError(1, cmd)
            return result

    docker = FlakyRemove()
    make_pool(tmp_path, runner=docker).start().close()
    assert docker.removed()[2:] == ["rcss3d-rl-0", "rcss3d-rl-1"]


def test_failed_start_rolls_back_the_containers_already_started(tmp_path):
    docker = FakeDocker(fail_on=3)
    pool = make_pool(tmp_path, count=3, runner=docker)
    with pytest.raises(subprocess.CalledProcessError):
        pool.start()
    assert docker.removed()[-2:] == ["rcss3d-rl-0", "rcss3d-rl-1"]


def test_port_wait_timeout_also_rolls_back(tmp_path):
    def never_ready(host, port, timeout):
        raise TimeoutError(port)

    docker = FakeDocker()
    with pytest.raises(TimeoutError):
        make_pool(tmp_path, runner=docker, waiter=never_ready).start()
    assert docker.removed()[-2:] == ["rcss3d-rl-0", "rcss3d-rl-1"]


def test_missing_fast_script_is_rejected_before_running_docker(tmp_path):
    docker = FakeDocker()
    with pytest.raises(FileNotFoundError):
        FastServerPool(1, fast_script=tmp_path / "missing.rb", runner=docker).start()
    assert docker.calls == []


def test_num_envs_below_one_is_rejected_with_exit_code_2(capsys):
    assert main(["--num-envs", "0"], env_factory=random_env_builder) == 2
    assert "--num-envs" in capsys.readouterr().err


def test_worker_env_offsets_the_ports_by_rank():
    seen = []
    args = build_parser().parse_args(["--agent-port", "4100", "--monitor-port", "4200"])
    _make_worker_env(args, 3, lambda a: seen.append((a.agent_port, a.monitor_port)) or RandomObsEnv())
    assert seen == [(4103, 4203)] and (args.agent_port, args.monitor_port) == (4100, 4200)


def test_single_env_is_not_vectorized():
    env = make_vec_env(build_parser().parse_args([]), random_env_builder)
    assert not isinstance(env, SubprocVecEnv)
    env.close()


def test_two_subprocess_envs_train_checkpoint_and_export_onnx(tmp_path):
    argv = [*QUICK, "--total-timesteps", "128", "--num-envs", "2", "--checkpoint-freq", "48", "--save-dir", str(tmp_path), "--export-onnx"]
    assert main(argv, env_factory=random_env_builder) == 0
    assert (tmp_path / "model.zip").exists() and (tmp_path / "walk_policy.onnx").exists()
    # 1 ロールアウト = 32 × 2 = 64 ステップ。2 環境で 2 ステップずつ進むため区切り 48 / 96 を跨いだ時点で保存される
    assert sorted(p.name for p in (tmp_path / "checkpoints").iterdir()) == ["model_48.zip", "model_96.zip"]


def test_spawn_servers_wraps_training_in_the_server_pool(tmp_path):
    events = []

    class RecordingPool:
        def __init__(self, count, agent_port, monitor_port, host, image):
            events.append(("init", count, agent_port, monitor_port, image))

        def __enter__(self):
            events.append("start")
            return self

        def __exit__(self, *exc):
            events.append("close")

    def env_builder(args):
        events.append("env")
        return RandomObsEnv()

    argv = [*QUICK, "--spawn-servers", "--docker-image", "img:1", "--save-dir", str(tmp_path)]
    assert main(argv, env_factory=env_builder, pool_factory=RecordingPool) == 0
    assert events == [("init", 1, 3100, 3200, "img:1"), "start", "env", "close"]


def test_server_pool_is_closed_even_if_training_fails(tmp_path, capsys):
    closed = []

    class RecordingPool:
        def __init__(self, *args, **kwargs):
            pass

        def __enter__(self):
            return self

        def __exit__(self, *exc):
            closed.append(True)

    class FailingEnv(RandomObsEnv):
        def reset(self, **kwargs):
            raise ConnectionError("no server")

    argv = [*QUICK, "--spawn-servers", "--save-dir", str(tmp_path)]
    assert main(argv, env_factory=lambda _: FailingEnv(), pool_factory=RecordingPool) == 1
    assert closed == [True] and "no server" in capsys.readouterr().err
