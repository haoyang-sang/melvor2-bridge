"""The mod's real HTTP server and queue, driven by the real client. Needs the .NET 10 SDK, not the game."""
import http.client
import json
import os
import shutil
import subprocess
import tempfile
import time
import unittest
from concurrent.futures import ThreadPoolExecutor

from melvor2 import BridgeError, Client
from melvor2.client import WINDOWS_CURL

HOST = os.path.join(os.path.dirname(__file__), "TestHost")


@unittest.skipUnless(shutil.which("dotnet"), "needs the .NET SDK")
class ServerTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run(["dotnet", "build", HOST, "-c", "Release", "--nologo", "-v", "q"], check=True, stdout=subprocess.DEVNULL)
        cls.host = subprocess.Popen(["dotnet", os.path.join(HOST, "bin/Release/net10.0/TestHost.dll")], stdout=subprocess.PIPE, text=True)
        cls.port = int(cls.host.stdout.readline())
        cls.dir = tempfile.TemporaryDirectory()
        cls.file = os.path.join(cls.dir.name, "connection.json")
        with open(cls.file, "w") as f:
            json.dump({"port": cls.port, "token": "secret"}, f)
        cls.client = Client(cls.file)

    @classmethod
    def tearDownClass(cls):
        cls.host.terminate()
        cls.host.wait()
        cls.host.stdout.close()
        cls.dir.cleanup()

    def raw(self, method="POST", path="/call", body='{"cmd":"echo"}', **headers):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=5)
        c.request(method, path, body, {"Authorization": "Bearer secret", **{k.replace("_", "-"): v for k, v in headers.items()}})
        r = c.getresponse()
        reply = json.loads(r.read())
        c.close()
        return r.status, reply

    def code(self, cmd):
        with self.assertRaises(BridgeError) as e:
            self.client.call(cmd)
        return e.exception.code

    def test_round_trip_with_awkward_text(self):
        text = 'quote " backslash \\ newline \n ünï 漢字'
        self.assertEqual(self.client.call("echo", item=text, left_out=None), {"item": text})

    @unittest.skipUnless(os.path.exists(WINDOWS_CURL), "WSL only")
    def test_windows_curl_transport(self):
        text = 'quote " backslash \\ newline \n ünï 漢字'
        body = json.dumps({"cmd": "echo", "args": {"item": text}})
        reply = json.loads(Client._curl(f"http://127.0.0.1:{self.port}/call", "secret", body))
        self.assertEqual(reply, {"ok": True, "data": {"item": text}})

    def test_errors_carry_their_code(self):
        self.assertEqual([self.code(c) for c in ("refuse", "crash", "nonsense")], ["refused", "internal", "not_found"])

    def test_server_survives_a_crashing_command(self):
        self.code("crash")
        self.assertEqual(self.client.call("echo", a=1), {"a": 1})

    def test_retry_until_it_works(self):
        self.assertEqual(self.client.call("retry"), {"tries": 5})

    def test_retry_gives_up(self):
        self.assertEqual(self.code("never"), "timeout")

    def test_a_timed_out_command_never_runs_later(self):
        before = self.client.call("late_count")
        self.client.call("pause")
        self.assertEqual(self.code("late"), "timeout")
        time.sleep(1.5)
        self.assertEqual(self.client.call("late_count"), before)

    def test_access_is_refused(self):
        self.assertEqual(self.raw(Authorization="Bearer wrong")[0], 401)
        self.assertEqual(self.raw(Origin="https://example.com")[0], 403)
        self.assertEqual(self.raw(Host="evil.example")[0], 403)
        self.assertEqual(self.raw("GET")[0], 404)

    def test_health_needs_no_token(self):
        self.assertEqual(self.raw("GET", "/health", None, Authorization="")[0], 200)

    def test_bad_requests(self):
        for body in ("", "{", "[]", '{"cmd":1}', '{"cmd":"echo","args":[]}'):
            self.assertEqual(self.raw(body=body)[0], 400, body)

    def test_many_at_once(self):
        with ThreadPoolExecutor(32) as pool:
            replies = list(pool.map(lambda n: self.client.call("echo", n=n)["n"], range(200)))
        self.assertEqual(replies, list(range(200)))


if __name__ == "__main__":
    unittest.main()
