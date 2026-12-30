"""Builds and starts TestHost: the mod's real server, queue and plan engine, with a scripted game instead of Melvor."""
import json
import os
import shutil
import subprocess
import tempfile

from melvor2 import Client

HOST = os.path.join(os.path.dirname(__file__), "TestHost")
DLL = os.path.join(HOST, "bin", "Release", "net10.0", "TestHost.dll")
HAVE_DOTNET = shutil.which("dotnet") is not None
_built = False


def build():
    """Once per test run. Test modules may run side by side, so only one build at a time."""
    global _built
    if _built:
        return
    import fcntl
    with open(os.path.join(tempfile.gettempdir(), "melvor2-testhost-build.lock"), "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        subprocess.run(["dotnet", "build", HOST, "-c", "Release", "--nologo", "-v", "q"], check=True,
                       stdout=subprocess.DEVNULL)
    _built = True


class Host:
    """One TestHost process. Give it the state folder of an earlier one to act as the game being restarted."""

    def __init__(self, state_dir=None):
        build()
        self._temp = tempfile.TemporaryDirectory()
        self.state_dir = state_dir or os.path.join(self._temp.name, "state")
        self.process = subprocess.Popen(["dotnet", DLL, self.state_dir], stdout=subprocess.PIPE, text=True)
        self.port = int(self.process.stdout.readline())
        self.file = os.path.join(self._temp.name, "connection.json")
        with open(self.file, "w") as f:
            json.dump({"port": self.port, "token": "secret"}, f)
        self.client = Client(self.file)

    def stop(self):
        """Ends the process and keeps the state folder, as closing the game does."""
        if self.process.poll() is None:
            self.process.terminate()
        self.process.wait()
        self.process.stdout.close()

    def close(self):
        self.stop()
        self._temp.cleanup()
