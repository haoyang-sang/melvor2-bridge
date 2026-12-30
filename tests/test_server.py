"""The mod's real HTTP server and queue, driven by the real client. Needs the .NET 10 SDK, not the game."""
import http.client
import json
import os
import time
import unittest
from concurrent.futures import ThreadPoolExecutor

from melvor2 import BridgeError, Client
from melvor2.client import WINDOWS_CURL
from tests.host import HAVE_DOTNET, Host


@unittest.skipUnless(HAVE_DOTNET, "needs the .NET SDK")
class ServerTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.host = Host()
        cls.port, cls.client = cls.host.port, cls.host.client

    @classmethod
    def tearDownClass(cls):
        cls.host.close()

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

    @unittest.skipUnless(os.path.exists(WINDOWS_CURL), "WSL only")
    def test_a_request_as_large_as_the_largest_plan_goes_through_windows_curl(self):
        # A plan file may be 64 KB and is sent twice over, as data and as its text. Each character can take six in JSON.
        text = '漢字 "ünï" \\\n' * 5000
        self.assertLess(len(text.encode()), 64 * 1024 * 2)
        body = json.dumps({"cmd": "echo", "args": {"plan": text, "source": text}})
        self.assertGreater(len(body), 300_000)
        reply = json.loads(Client._curl(f"http://127.0.0.1:{self.port}/call", "secret", body))
        self.assertEqual(reply, {"ok": True, "data": {"plan": text, "source": text}})

    def test_a_request_that_is_too_large_is_told_so(self):
        with self.assertRaises(BridgeError) as e:
            self.client.call("echo", text="x" * 1_100_000)
        self.assertEqual(e.exception.code, "too_large")
        status, reply = self.raw(body="{}", Content_Length="1100000")
        self.assertEqual((status, reply["error"]["code"]), (413, "too_large"))

    def test_errors_carry_their_code(self):
        self.assertEqual([self.code(c) for c in ("refuse", "crash", "nonsense")], ["refused", "internal", "not_found"])

    def test_server_survives_a_crashing_command(self):
        self.code("crash")
        self.assertEqual(self.client.call("echo", a=1), {"a": 1})

    def test_a_reply_may_still_read_the_request(self):
        self.assertEqual(self.client.call("lazy", b=1, a=2), ["b", "a"])

    def test_a_reply_is_worked_out_on_the_main_thread(self):
        self.assertEqual(self.client.call("lazy_thread"), [True])

    def test_a_reply_that_cannot_be_written_is_an_error(self):
        self.assertEqual(self.code("unwritable"), "internal")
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
