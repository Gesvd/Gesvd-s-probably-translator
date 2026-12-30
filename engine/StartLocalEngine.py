import argparse
import http.client
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
import uuid


HOST = "127.0.0.1"
PORT = 17861
API_PATH = "/runtime-translator"
ENGINE = Path(__file__).resolve().parent / "LocalEngine"


def request(method, path, body=None, timeout=2):
    connection = http.client.HTTPConnection(HOST, PORT, timeout=timeout)
    try:
        headers = {"Content-Type": "application/json"} if body is not None else {}
        connection.request(method, API_PATH + path, body, headers)
        response = connection.getresponse()
        if response.status != 200:
            raise RuntimeError(f"本地引擎返回 HTTP {response.status}。")
        return response.read(65536).decode("utf-8")
    finally:
        connection.close()


def wait_until_ready(process, identity):
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError(f"本地引擎提前退出，退出码 {process.returncode}。")
        try:
            if request("GET", "/health").strip() == identity:
                return
        except (OSError, http.client.HTTPException, RuntimeError):
            pass
        time.sleep(0.5)
    raise RuntimeError("等待本地引擎就绪超时。")


def test_translation():
    body = json.dumps({"q": ["Hello world."], "source": "en", "target": "zh"})
    result = json.loads(request("POST", "/translate", body, timeout=30))
    translations = result.get("translatedTexts")
    if (not isinstance(translations, list) or len(translations) != 1
            or not isinstance(translations[0], str)
            or not any("\u4e00" <= char <= "\u9fff" for char in translations[0])):
        raise RuntimeError("本地引擎未返回英文到简中的测试译文。")
    print(f"英译简中自检通过：{translations[0]}")


def run(data, check):
    python = ENGINE / "runtime" / "python.exe"
    server = ENGINE / "serve.py"
    if not all(file.is_file() for file in (python, server, ENGINE / "READY.json")):
        raise RuntimeError(f"本地引擎文件不完整。请检查 {ENGINE}")

    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        try:
            probe.bind((HOST, PORT))
        except OSError as error:
            raise RuntimeError(f"本机端口 {PORT} 已被占用。请先关闭已打开的本地引擎窗口。") from error

    identity = uuid.uuid4().hex
    print(f"正在启动本地引擎。日志位于 {data / 'engine.log'}")
    with subprocess.Popen(
        [str(python), "-B", "-u", str(server), "--port", str(PORT), "--parent-pid", str(os.getpid()),
         "--identity", identity, "--data", str(data)], cwd=ENGINE, creationflags=subprocess.CREATE_NO_WINDOW,
    ) as process:
        try:
            wait_until_ready(process, identity)
            if check:
                test_translation()
                return 0
            print(f"本地引擎已就绪：http://{HOST}:{PORT}{API_PATH}/translate")
            print("使用游戏里的本地引擎时请保持此窗口打开。按 Ctrl+C 可关闭引擎。")
            result = process.wait()
            if result:
                raise RuntimeError(f"本地引擎已退出，退出码 {result}。")
            return 0
        finally:
            if process.poll() is None:
                process.terminate()


def main():
    parser = argparse.ArgumentParser(description="Start the bundled LibreTranslate companion.")
    parser.add_argument("--check", action="store_true", help="translate one sample, then stop")
    args = parser.parse_args()
    try:
        if args.check:
            with tempfile.TemporaryDirectory(prefix="GesvdLocalEngine-") as temporary:
                return run(Path(temporary), check=True)
        data = Path(os.environ["LOCALAPPDATA"]) / "GesvdProbablyTranslator" / "LocalEngine"
        return run(data, check=False)
    except KeyboardInterrupt:
        print("本地引擎已停止。")
        return 0
    except (OSError, KeyError, ValueError, RuntimeError, http.client.HTTPException) as error:
        print(str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
