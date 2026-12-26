import argparse
import hashlib
import json
import math
import os
import platform
import re
import selectors
import shutil
import signal
import statistics
import struct
import subprocess
import sys
import tempfile
import time
import zlib
from contextlib import contextmanager
from pathlib import Path


HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
DEFAULT_RELEASE = REPO / "src/ClipboardPal.App/bin/Release/net10.0"
SIZES = [(860, 245), (1280, 720), (1920, 1080)]
MODELS = ("det.onnx", "cls.onnx", "rec.onnx", "keys.txt")
GLYPHS = {
    " ": [0, 0, 0, 0, 0, 0, 0],
    "1": [4, 12, 4, 4, 4, 4, 14],
    "2": [14, 17, 1, 2, 4, 8, 31],
    "3": [30, 1, 1, 14, 1, 1, 30],
    "A": [14, 17, 17, 31, 17, 17, 17],
    "C": [14, 17, 16, 16, 16, 17, 14],
    "E": [31, 16, 16, 30, 16, 16, 31],
    "L": [16, 16, 16, 16, 16, 16, 31],
    "O": [14, 17, 17, 17, 17, 17, 14],
    "R": [30, 17, 17, 30, 20, 18, 17],
    "S": [15, 16, 16, 14, 1, 1, 30],
    "T": [31, 4, 4, 4, 4, 4, 4],
}
FIXTURE_LINES = ("OCR TEST 123", "LOCAL OCR 321")


class BenchmarkError(Exception):
    """An error with a diagnostic safe to report without paths or OCR data."""


def make_fixture(path, width, height):
    """Write a deterministic grayscale PNG using fixed-size bitmap glyphs."""
    scale = 6
    stride = width + 1
    scanlines = bytearray((b"\0" + b"\xff" * width) * height)
    top = (height - 17 * scale) // 2
    for line_index, line in enumerate(FIXTURE_LINES):
        left = (width - (6 * len(line) - 1) * scale) // 2
        for letter_index, letter in enumerate(line):
            for row, bits in enumerate(GLYPHS[letter]):
                for column in range(5):
                    if bits & (1 << (4 - column)):
                        x = left + (letter_index * 6 + column) * scale
                        y = top + (line_index * 10 + row) * scale
                        for offset in range(scale):
                            start = (y + offset) * stride + x + 1
                            scanlines[start:start + scale] = b"\0" * scale

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    png = b"\x89PNG\r\n\x1a\n"
    png += chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 0, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(scanlines)) + chunk(b"IEND", b"")
    path.write_bytes(png)


def stage_release(source, destination):
    """Freeze the managed build, models, and host RID native libraries in the temporary workspace."""
    destination.mkdir()
    for artifact in source.iterdir():
        if artifact.suffix == ".dll" or artifact.name in {"ClipboardPal.deps.json", "ClipboardPal.runtimeconfig.json"}:
            shutil.copyfile(artifact, destination / artifact.name)
    shutil.copytree(source / "OcrModels", destination / "OcrModels")
    machine = {"arm64": "arm64", "aarch64": "arm64", "x86_64": "x64"}.get(platform.machine())
    if sys.platform == "darwin" and machine == "arm64":
        rids = ("osx", "osx-arm64")
    elif sys.platform == "linux" and machine in {"arm64", "x64"}:
        rids = (f"linux-{machine}",)
    else:
        raise BenchmarkError("unsupported benchmark host")
    for rid in rids:
        shutil.copytree(source / "runtimes" / rid, destination / "runtimes" / rid)


def build_worker(workspace, release, environment):
    """Build from copied sources with an empty NuGet source list and isolated SDK state."""
    source = workspace / "worker"
    source.mkdir()
    for filename in ("ReuseWorker.cs", "ReuseWorker.csproj"):
        shutil.copyfile(HERE / filename, source / filename)
    shutil.copyfile(REPO / "global.json", workspace / "global.json")
    config = workspace / "nuget.config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>\n", encoding="utf-8")
    built = subprocess.run(
        ["dotnet", "build", "ReuseWorker.csproj", "--configuration", "Release", "--configfile", str(config),
         "--disable-build-servers", "--nologo", f"-p:ReleaseDirectory={release}", "--output", str(workspace / "out")],
        cwd=source, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=60, check=False,
    )
    if built.returncode != 0:
        codes = sorted(set(re.findall(rb"\berror ([A-Z]+[0-9]+)\b", built.stdout)))
        suffix = ", ".join(code.decode("ascii") for code in codes)
        raise BenchmarkError(f"offline build failed ({built.returncode}{', ' + suffix if suffix else ''})")
    shutil.copyfile(workspace / "out/ReuseWorker.dll", release / "ReuseWorker.dll")


@contextmanager
def worker(command, workspace, environment):
    """Own one worker process group and reap it on normal completion, failure, or interruption."""
    with subprocess.Popen(command, cwd=workspace, env=environment, start_new_session=True, bufsize=0,
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as child:
        try:
            yield child
        finally:
            if child.poll() is None:
                try:
                    os.killpg(child.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                child.wait(timeout=5)


def verify_response(response):
    """Require a successful result for the known fixture and a finite mean confidence."""
    result = json.loads(response)
    confidence = result.get("Confidence")
    if (result.get("Outcome") != 0 or result.get("Error") is not None
            or result.get("Text", "").split() != " ".join(FIXTURE_LINES).split()
            or not isinstance(confidence, (float, int)) or not math.isfinite(confidence) or not 0 <= confidence <= 1):
        raise BenchmarkError("unexpected synthetic OCR result")
    return result


def cold_request(command, image, workspace, environment):
    """Measure one shipped worker from process creation through stdout EOF and exit."""
    started = time.monotonic()
    with worker(command, workspace, environment) as child:
        stdout, _ = child.communicate(os.fsencode(image), timeout=30)
        elapsed = (time.monotonic() - started) * 1000
        if child.returncode != 0:
            raise BenchmarkError("cold worker failed")
        return elapsed, verify_response(stdout)


def reuse_request(child, image, timeout=30, started=None):
    """Send one request and read its complete reply within a monotonic deadline."""
    if started is None:
        started = time.monotonic()
    deadline = started + timeout
    child.stdin.write(os.fsencode(image) + b"\n")
    response = bytearray()
    with selectors.DefaultSelector() as selector:
        selector.register(child.stdout, selectors.EVENT_READ)
        while time.monotonic() < deadline and selector.select(max(0, deadline - time.monotonic())):
            block = child.stdout.read(4096)
            if not block or len(response) + len(block) > 16384:
                raise BenchmarkError("invalid reuse worker response")
            response.extend(block)
            if b"\n" in block:
                elapsed = (time.monotonic() - started) * 1000
                return elapsed, verify_response(response)
    raise TimeoutError("reuse worker reply deadline")


def resident_mib(child):
    """Read only the owned worker's RSS from ps, whose unit is KiB on both supported hosts."""
    rss = subprocess.check_output(["ps", "-o", "rss=", "-p", str(child.pid)], timeout=5, stderr=subprocess.DEVNULL)
    return round(int(rss) / 1024, 1)


def stop_worker(child):
    """Close stdin and require a clean exit with no additional protocol output."""
    started = time.monotonic()
    child.stdin.close()
    if child.wait(timeout=5) != 0 or child.stdout.read(1):
        raise BenchmarkError("reuse worker did not stop cleanly")
    return round((time.monotonic() - started) * 1000, 1)


def reuse_series(command, image, count, workspace, environment):
    """Measure initial load, steady requests, idle RSS and the first request after the idle period."""
    started = time.monotonic()
    with worker(command, workspace, environment) as child:
        first = reuse_request(child, image, started=started)
        warm = [reuse_request(child, image) for _ in range(count)]
        idle_start = time.monotonic()
        rss = {}
        for idle_seconds in (0, 2, 10):
            time.sleep(max(0, idle_start + idle_seconds - time.monotonic()))
            rss[str(idle_seconds)] = resident_mib(child)
        after_idle = reuse_request(child, image)
        return first, warm, rss, after_idle, stop_worker(child)


def check_timeout_recovery(command, image, expected, workspace, environment):
    """Force a request deadline, confirm the worker was reaped and retry the fixture in a new worker."""
    try:
        with worker(command, workspace, environment) as child:
            reuse_request(child, image)
            reuse_request(child, image, timeout=0.005)
    except TimeoutError:
        if child.returncode != -signal.SIGKILL:
            raise BenchmarkError("timed-out worker was not killed and reaped") from None
    else:
        raise BenchmarkError("forced deadline did not expire")
    with worker(command, workspace, environment) as restarted:
        _, response = reuse_request(restarted, image)
        if response != expected:
            raise BenchmarkError("worker restart returned a different result")
        stop_worker(restarted)


def summarize(series):
    """Report wall-clock order statistics without reporting response bodies."""
    milliseconds = [sample[0] for sample in series]
    return {"n": len(series), "median": round(statistics.median(milliseconds), 1),
            "min": round(min(milliseconds), 1), "max": round(max(milliseconds), 1)}


def interrupted(_signum, _frame):
    """Unwind the temporary workspace and worker when the benchmark receives SIGTERM."""
    raise KeyboardInterrupt


def main():
    """Run the serial comparison using exclusively generated inputs in temporary storage."""
    parser = argparse.ArgumentParser(description=main.__doc__)
    parser.add_argument("--release", type=Path, default=DEFAULT_RELEASE, help="Existing framework-dependent Release directory")
    parser.add_argument("--samples", type=int, default=9, choices=range(3, 31), metavar="3..30", help="Samples per mode and dimension (default: 9)")
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, interrupted)

    with tempfile.TemporaryDirectory(prefix="clipboardpal-ocr-") as temporary:
        workspace = Path(temporary).resolve()
        environment = {key: os.environ[key] for key in ("PATH", "DOTNET_ROOT", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X64")
                       if key in os.environ}
        environment.update({
            "CLIPBOARDPAL_DATA_DIR": str(workspace / "unused-profile"),
            "DOTNET_CLI_HOME": str(workspace / "dotnet"),
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true",
            "DOTNET_NOLOGO": "1",
            "NUGET_PACKAGES": str(workspace / "nuget"),
        })
        release = workspace / "release"
        stage_release(args.release.resolve(), release)
        build_worker(workspace, release, environment)
        cold = ["dotnet", str(release / "ClipboardPal.dll"), "--onnx-worker"]
        reuse = ["dotnet", "exec", "--depsfile", str(release / "ClipboardPal.deps.json"), "--runtimeconfig",
                 str(release / "ClipboardPal.runtimeconfig.json"), str(release / "ReuseWorker.dll")]
        artifacts = ["ClipboardPal.dll", "ClipboardPal.deps.json", *(f"OcrModels/{model}" for model in MODELS)]
        print(json.dumps({"sha256": {name: hashlib.sha256((release / name).read_bytes()).hexdigest()
                                     for name in artifacts}}), flush=True)

        for width, height in SIZES:
            image = workspace / f"fixture-{width}x{height}.png"
            make_fixture(image, width, height)
            before = args.samples // 2
            cold_samples = [cold_request(cold, image, workspace, environment) for _ in range(before)]
            first, warm, rss, after_idle, stop_ms = reuse_series(reuse, image, args.samples, workspace, environment)
            cold_samples.extend(cold_request(cold, image, workspace, environment) for _ in range(args.samples - before))
            expected = cold_samples[0][1]
            compared = [*cold_samples, first, *warm, after_idle]
            if any(result != expected for _, result in compared):
                raise BenchmarkError("cold and reusable worker response mismatch")
            print(json.dumps({"size": [width, height], "cold_ms": summarize(cold_samples), "warm_ms": summarize(warm),
                              "first_reuse_ms": round(first[0], 1), "after_idle_ms": round(after_idle[0], 1),
                              "worker_rss_mib_after_idle_s": rss, "clean_exit_ms": stop_ms,
                              "equal_responses": len(compared)}), flush=True)

        check_timeout_recovery(reuse, image, expected, workspace, environment)
        if (workspace / "unused-profile").exists():
            raise BenchmarkError("worker unexpectedly created the isolated profile")
        print(json.dumps({"timeout_kill_and_restart": "passed", "created_profile": False}))


if __name__ == "__main__":
    try:
        main()
    except BenchmarkError as error:
        sys.exit(f"Benchmark failed: {error}")
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(f"Benchmark failed ({type(error).__name__})")
    except KeyboardInterrupt:
        sys.exit(130)
