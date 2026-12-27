"""Client of SeMcp, the Pulsar plugin that runs C# inside the running game (MCP over HTTP on localhost). From the misterbot repo.
The address and key come from SeMcp's own config. Never print the key: it runs any code on this machine."""
import base64
import json
import os
import re
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

DATA = Path(os.environ["SE_DATA_DIR"]) if "SE_DATA_DIR" in os.environ else \
    Path(os.environ["APPDATA"]) / "SpaceEngineers" if os.name == "nt" else Path.home() / ".config/SpaceEngineers"
HELPERS = Path(__file__).with_name("helpers.cs")
USINGS = ("VRage", "Sandbox.Common.ObjectBuilders", "VRage.Voxels", "Sandbox.Engine.Voxels.Planet", "System.Collections", "System.Collections.Generic", "System.Globalization", "System.IO", "System.Linq", "System.Reflection",
          "System.Text", "System.Text.RegularExpressions", "Sandbox.Definitions", "Sandbox.Engine.Utils", "Sandbox.Engine.Voxels", "Sandbox.Game.Entities",
          "Sandbox.Game.Entities.Character", "Sandbox.Game.Gui", "Sandbox.Game.Multiplayer", "Sandbox.Game.World", "Sandbox.Graphics.GUI", "VRage.FileSystem", "VRage.Game",
          "VRage.Game.Components", "VRage.Game.Entity", "VRage.Game.ModAPI", "VRage.ObjectBuilders", "VRage.Utils", "VRageMath")


class GameError(AssertionError):
    """A script failed inside the game."""


class NoAnswer(Exception):
    """The game did not answer: closed, or busy loading a world."""


class SeMcp:
    def __init__(self):
        config = DATA / "Storage/SeMcp.cfg"
        if not config.exists():
            raise NoAnswer("SeMcp has never run here")
        root = ET.parse(config).getroot()
        self._url, self._key = f"http://localhost:{root.findtext('Port') or 9876}/", root.findtext("SecretKey")
        self._session, self._id = None, 0
        self._helpers = HELPERS.read_text()
        self._post("initialize", {"protocolVersion": "2025-03-26", "capabilities": {}, "clientInfo": {"name": "watermodshader-tests", "version": "1"}}, timeout=10)
        self._post("notifications/initialized", notify=True)

    def _post(self, method, params=None, notify=False, timeout=60):
        body = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            body["params"] = params
        if not notify:
            self._id += 1
            body["id"] = self._id
        headers = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream", "Authorization": "Bearer " + self._key}
        if self._session:
            headers["Mcp-Session-Id"] = self._session
        try:
            with urllib.request.urlopen(urllib.request.Request(self._url, json.dumps(body).encode(), headers), timeout=timeout) as response:
                self._session = response.headers.get("Mcp-Session-Id") or self._session
                text = response.read().decode("utf-8", "replace").strip()
        except urllib.error.HTTPError as e:
            raise GameError(f"SeMcp refused the request (HTTP {e.code})") from None
        except OSError as e:
            raise NoAnswer(e.__class__.__name__) from None
        if not text:
            return None
        if not text.startswith("{"):
            text = [line[5:] for line in text.splitlines() if line.startswith("data:")][-1]
        return json.loads(text)

    def call(self, tool, arguments, timeout=60):
        reply = self._post("tools/call", {"name": tool, "arguments": arguments}, timeout=timeout)
        if "error" in reply:
            raise GameError(reply["error"].get("message"))
        content = reply["result"].get("content", [])
        text = "".join(c.get("text", "") for c in content if c.get("type") == "text").strip()
        text = "" if text == "(no output)" else text
        if reply["result"].get("isError"):
            raise GameError("script failed in the game:\n" + text)
        return text, [base64.b64decode(c["data"]) for c in content if c.get("type") == "image"]

    def run(self, code, timeout=60, helpers=True, **values):
        """Runs C# statements. `$name$` in the code becomes the value as a C# literal; a list of three numbers becomes a point."""
        def literal(match):
            value = values[match.group(1)]
            if isinstance(value, (list, tuple)):
                return "new Vector3D(%s)" % ", ".join(repr(float(x)) for x in value)
            return json.dumps(value)
        arguments = {"code": re.sub(r"\$(\w+)\$", literal, code), "usings": list(USINGS)}
        if helpers:
            arguments["class_body"] = self._helpers
        return self.call("execute_code", arguments, timeout)[0]

    def picture(self):
        images = self.call("take_screenshot", {"ignore_sprites": True})[1]
        if not images:
            raise GameError("the game returned no picture")
        return images[0]
