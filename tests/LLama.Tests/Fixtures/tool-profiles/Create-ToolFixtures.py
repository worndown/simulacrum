"""Render independent prompt expectations with Jinja2 3.1.6 and the pinned templates.

Run from any directory. No models, network or native libraries are needed.
"""
import json
from pathlib import Path
from jinja2 import Environment

ROOT = Path(__file__).parent
ENV = Environment()
# Model-template runtimes return a plain string from tojson. Jinja's web-oriented
# Markup return type would HTML-escape Harmony headers concatenated with a result.
ENV.filters["tojson"] = lambda value, indent=None: json.dumps(value, sort_keys=True, indent=indent).replace("<", "\\u003c").replace(">", "\\u003e").replace("&", "\\u0026").replace("'", "\\u0027")
SCHEMA = {
    "type": "object",
    "properties": {
        "city": {"type": "string"},
        "count": {"type": "integer"},
        "enabled": {"type": "boolean"},
        "tags": {"type": "array", "items": {"type": "string"}},
        "config": {"type": "object", "properties": {"units": {"type": "string"}}},
    },
    "required": ["city"],
    "additionalProperties": False,
}
FUNCTION = {"name": "weather", "description": "Get current weather.", "parameters": SCHEMA}
CALL = {"function": {"name": "weather", "arguments": {
    "city": "Seattle", "count": 2, "enabled": True, "tags": ["red", "blue"], "config": {"units": "C"}
}}}
MESSAGES = [
    {"role": "system", "content": "Use the weather tool."},
    {"role": "user", "content": "What is the weather in Seattle?"},
    {"role": "assistant", "content": "", "reasoning_content": "Need current data.", "thinking": "Need current data.", "tool_calls": [CALL]},
    {"role": "tool", "content": {"temperature": 17, "condition": "rain"}},
]
(ROOT / "request.json").write_text(json.dumps({"function": FUNCTION, "messages": MESSAGES}, indent=2) + "\n", encoding="utf-8")
for source in ROOT.glob("*.jinja"):
    if source.name == "gpt-oss-standard.jinja":
        continue  # Identical to the embedded template after LF normalization.
    template = ENV.from_string(source.read_text(encoding="utf-8"))
    for scenario in ("initial", "replay", "history-only"):
        messages = json.loads(json.dumps(MESSAGES[:2] if scenario == "initial" else MESSAGES))
        if source.name.startswith("qwen") and scenario != "initial":
            messages[-1]["content"] = json.dumps(messages[-1]["content"], sort_keys=True)
        rendered = template.render(
            messages=messages,
            tools=None if scenario == "history-only" else [{"type": "function", "function": FUNCTION}],
            add_generation_prompt=True,
            bos_token="<|begin_of_text|>",
            strftime_now=lambda fmt: "29 Oct 2026" if fmt == "%d %b %Y" else "2026-10-29",
        )
        (ROOT / f"{source.stem}-{scenario}.prompt").write_bytes(rendered.encode("utf-8"))
