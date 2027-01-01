#!/usr/bin/env python3
"""Deterministic substitute for installed CLIs. Run from a disposable fixture directory only."""
import json
import os
from pathlib import Path
import subprocess
import sys
import time


def emit(**values):
    print(json.dumps(values, ensure_ascii=False), flush=True)


def main():
    program = Path(__file__).resolve()
    folder = program.parent
    args = sys.argv[1:]
    claude = program.name == "claude"
    behavior = (folder / "behavior").read_text().strip()
    auth = "status" in args
    args_log = folder / (program.name + ".jsonl")
    with args_log.open("a", encoding="utf-8") as log:
        log.write(json.dumps(dict(auth=auth, args=args, cwd=os.getcwd(), pid=os.getpid(),
                                  model=os.getenv("LOCC_AI_MODEL"), role=os.getenv("LOCC_AI_ROLE"),
                                  budget=os.getenv("LOCC_AI_MAX_OUTPUT_TOKENS"),
                                  leaked=any(k in os.environ for k in ["LOCC_AI_API_KEY", "LOCC_AI_ENDPOINT",
                                      "ANTHROPIC_API_KEY", "OPENAI_API_KEY", "CODEX_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN",
                                      "ANTHROPIC_BASE_URL", "OPENAI_BASE_URL", "LOCC_AI_CONFIG", "PRIVATE_TEST_SECRET",
                                      "GH_TOKEN", "GITHUB_TOKEN", "COPILOT_GITHUB_TOKEN", "COPILOT_PROVIDER_API_KEY",
                                      "COPILOT_PROVIDER_BASE_URL", "GEMINI_API_KEY", "AGY_ADC_AUTH"]))) + "\n")
    if auth:
        if behavior == "login-wait":
            (folder / "waiting").touch()
            while not (folder / "continue").exists():
                time.sleep(0.02)
        if claude:
            emit(loggedIn=True, apiProvider="firstParty", authMethod="api_key" if behavior == "key" else "claude.ai")
        elif behavior == "not-signed-in":
            print("Not logged in using ChatGPT", file=sys.stderr)
        else:
            print("Logged in using " + ("an API key" if behavior == "key" else "ChatGPT"), file=sys.stderr)
        return
    if behavior in ("timeout", "orphan"):
        child = subprocess.Popen([sys.executable, "-c", "import time;time.sleep(12)"])
        (folder / "child").write_text(str(child.pid))
        if behavior == "orphan":
            return
        time.sleep(45)
        return
    if behavior == "overflow":
        sys.stdout.write("x" * (6 * 1024 * 1024))
        return
    if behavior == "fail":
        print("SECRET-CLI-DIAGNOSTIC", file=sys.stderr)
        print("SECRET-CLI-OUTPUT")
        sys.exit(9)
    if behavior == "empty":
        return
    if behavior == "invalid-encoding":
        sys.stdout.buffer.write(b'{"items":[{"n":1,"text":"Bad\xffdata"}]}')
        return
    if behavior == "invalid-envelope":
        emit(**{"SECRET-CLI-ERROR": "failure"})
        return
    if behavior == "bad":
        print("no json SECRET-CLI-OUTPUT")
        return

    prompt = sys.stdin.buffer.read().decode("utf-8")
    (folder / (program.name + ".prompt")).write_text(prompt, encoding="utf-8")
    if "Review the supplied game translations" in prompt:
        item = {"n": 1, "verdict": "pass", "issues": []}
    elif "Inspect source messages" in prompt:
        item = {"n": 1, "issues": []}
    else:
        item = {"n": 1, "text": "Start" if claude else "Play"}
    if behavior == "repair" and "repair" not in prompt:
        item = {"n": 1, "text": "Bad {"}
    content = json.dumps({"items": [item]})
    if behavior == "fenced":
        content = "\x60\x60\x60json\n" + content + "\n\x60\x60\x60"
    usage = {"input_tokens": 41, "output_tokens": 7}
    if behavior == "no-usage":
        usage = {}
    if behavior == "null-usage":
        usage = None
    if behavior == "flood":
        sys.stderr.write("x" * 90000)
    if program.name == "local tool":
        print(content)
    elif claude:
        emit(type="result", subtype="success", result=content, is_error=behavior == "reported-error",
             session_id="DO-NOT-PERSIST", usage=usage, total_cost_usd=1.5)
    else:
        emit(type="thread.started", thread_id="DO-NOT-PERSIST")
        if behavior == "out-of-order":
            emit(type="item.completed", item={"type": "agent_message", "text": content})
            emit(type="turn.started")
            emit(type="turn.completed", usage=usage)
            return
        emit(type="turn.started")
        emit(type="item.completed", item={"type": "agent_message", "text": "Intermediate note"})
        emit(type="item.completed", item={"type": "agent_message", "text": content})
        if behavior == "reported-error":
            emit(type="turn.failed", error={"message": "SECRET-CLI-OUTPUT"})
        else:
            emit(type="turn.completed", usage=usage)
            if behavior == "unfinished":
                emit(type="turn.started")
            if behavior == "duplicate-turn":
                emit(type="turn.completed", usage=usage)


if __name__ == "__main__":
    main()
