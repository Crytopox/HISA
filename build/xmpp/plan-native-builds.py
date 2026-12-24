"""Decides which XMPP libraries the workflow has to build.

A library that an earlier run built and tested from the same inputs is reused, so a run only waits for a macOS or
Windows runner when something changed. Expects GITHUB_REPOSITORY and GITHUB_TOKEN, and writes "key" and "matrix" to
GITHUB_OUTPUT.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import urllib.request

INPUTS = (
    ".github/workflows/xmpp-native.yml",
    "build/xmpp/build-native.sh",
    "build/xmpp/harden-libstrophe.py",
    "build/xmpp/native-smoke.c",
    "src/Hisa.Services/Xmpp/LibstropheSession.cs",
    "tests/Hisa.Services.Tests/XmppNativeTests.cs",
)

RUNNERS = {
    "win-x64": "windows-2025",
    "linux-x64": "ubuntu-24.04",
    "linux-arm64": "ubuntu-24.04-arm",
    "linux-musl-x64": "ubuntu-24.04",
    "osx-x64": "macos-26-intel",
    "osx-arm64": "macos-26",
}


def input_key():
    digest = hashlib.sha256()
    for name in INPUTS:
        text = (Path(__file__).parents[2] / name).read_bytes().replace(b"\r\n", b"\n")
        if name.endswith(".yml"):
            # A newer version of an action does not change the libraries.
            text = re.sub(rb"(?m)^( *(?:- )?uses: \S+)@\S+", rb"\1", text)
        digest.update(name.encode() + b"\0" + text + b"\0")
    return digest.hexdigest()[:16]


def find_run(name):
    """Returns the run that holds a usable artifact with this name, or an empty string."""
    url = f"https://api.github.com/repos/{os.environ['GITHUB_REPOSITORY']}/actions/artifacts?per_page=100&name={name}"
    headers = {"Accept": "application/vnd.github+json"}
    if os.environ.get("GITHUB_TOKEN"):
        headers["Authorization"] = f"Bearer {os.environ['GITHUB_TOKEN']}"
    try:
        with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as response:
            artifacts = json.load(response)["artifacts"]
    except (OSError, ValueError, KeyError) as error:
        print(f"::warning::Could not look for {name}, so it is built again: {error}")
        return ""
    for artifact in sorted(artifacts, key=lambda item: item["created_at"], reverse=True):
        run = artifact.get("workflow_run") or {}
        # A pull request from a fork could upload anything under this name.
        own = run.get("head_repository_id") is not None and run["head_repository_id"] == run.get("repository_id")
        if own and artifact["name"] == name and not artifact["expired"]:
            return str(run["id"])
    return ""


key = input_key()
matrix = []
for runtime, runner in RUNNERS.items():
    run = find_run(f"xmpp-{runtime}-{key}")
    print(f"{runtime}: {f'reused from run {run}' if run else 'to build'}")
    matrix.append({"runtime": runtime, "runner": "ubuntu-24.04" if run else runner, "reuse_run": run})

with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
    output.write(f"key={key}\nmatrix={json.dumps({'include': matrix})}\n")
