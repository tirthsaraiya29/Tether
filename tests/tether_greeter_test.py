import builtins
import importlib.machinery
import importlib.util
import io
import os
import socket
import struct
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

GREETER_PATH = Path(__file__).resolve().parents[1] / "tools" / "tether-greeter" / "tether-greeter"


def load_greeter():
    loader = importlib.machinery.SourceFileLoader("tether_greeter", str(GREETER_PATH))
    spec = importlib.util.spec_from_loader("tether_greeter", loader)
    module = importlib.util.module_from_spec(spec)
    loader.exec_module(module)
    return module


class FakeSocket:
    def __init__(self, response_header):
        self._data = response_header
        self._offset = 0

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb):
        return False

    def settimeout(self, timeout):
        pass

    def connect(self, path):
        pass

    def sendall(self, data):
        pass

    def recv(self, size):
        chunk = self._data[self._offset:self._offset + size]
        self._offset += len(chunk)
        return chunk


class TetherGreeterTests(unittest.TestCase):
    def setUp(self):
        self.greeter = load_greeter()
        fd, self.socket_path = tempfile.mkstemp(prefix="tether-greeter-test-")
        os.close(fd)

    def tearDown(self):
        try:
            os.unlink(self.socket_path)
        except OSError:
            pass

    def test_oversized_status_response_is_rejected(self):
        oversized_header = struct.pack(">I", self.greeter.MAX_RESPONSE_BYTES + 1)
        with mock.patch.object(self.greeter.socket, "socket", return_value=FakeSocket(oversized_header)):
            result = self.greeter.query_daemon_status(socket_path=self.socket_path)
        self.assertEqual("ERROR", result["status"])
        self.assertIn("oversized", result.get("error", ""))

    def test_oversized_action_response_is_rejected(self):
        oversized_header = struct.pack(">I", self.greeter.MAX_RESPONSE_BYTES + 1)
        with mock.patch.object(self.greeter.socket, "socket", return_value=FakeSocket(oversized_header)):
            result = self.greeter.send_daemon_action("RESTART_REQUEST", socket_path=self.socket_path)
        self.assertEqual("ERROR", result["status"])
        self.assertEqual("oversized response", result["error"])

    def test_incomplete_length_prefix_is_rejected(self):
        with mock.patch.object(self.greeter.socket, "socket", return_value=FakeSocket(b"\x00\x00")):
            result = self.greeter.query_daemon_status(socket_path=self.socket_path)
        self.assertEqual("ERROR", result["status"])

    def test_cli_offline_returns_nonzero_on_eof(self):
        with mock.patch.object(self.greeter, "query_daemon_status", return_value={"status": "OFFLINE", "daemonRunning": False, "phoneConnected": False}), \
             mock.patch.object(builtins, "input", side_effect=EOFError):
            with redirect_stdout(io.StringIO()):
                code = self.greeter.run_cli_greeter()
        self.assertEqual(1, code)

    def test_cli_quit_online_returns_zero(self):
        status = {"status": "ONLINE", "daemonRunning": True, "phoneConnected": False}
        with mock.patch.object(self.greeter, "query_daemon_status", return_value=status), \
             mock.patch.object(builtins, "input", return_value="q"):
            with redirect_stdout(io.StringIO()):
                code = self.greeter.run_cli_greeter()
        self.assertEqual(0, code)


if __name__ == "__main__":
    unittest.main()
