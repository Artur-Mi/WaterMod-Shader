"""Prints the header with SeMcp's key for Claude Code (.mcp.json, headersHelper), read from the plugin's own config each time.
The key runs any code on this machine: it is never written into the repository, and this is only for a program to read."""
import json
import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

data = Path(os.environ["APPDATA"]) / "SpaceEngineers" if os.name == "nt" else Path.home() / ".config/SpaceEngineers"
config = Path(os.environ.get("SE_DATA_DIR", data)) / "Storage/SeMcp.cfg"
if not config.exists():
    sys.exit(f"SeMcp has never run here: no {config}")
print(json.dumps({"Authorization": "Bearer " + (ET.parse(config).getroot().findtext("SecretKey") or "")}))
