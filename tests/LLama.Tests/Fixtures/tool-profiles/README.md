# Native tool protocol references

These are the exact embedded templates used by the provider's compatibility checks,
stored as UTF-8 with LF line endings. Line endings are normalized before detection.
Changing any other template text requires reviewing its rendering/parser contract and
adding independent prompt fixtures. Architecture corroboration is also required;
filenames and a `tools` keyword cannot enable a profile.

| Reference | Source | Normalized template SHA-256 |
|---|---|---|
| `qwen-json.jinja` | Qwen/Qwen3-1.7B-GGUF, revision `90862c4b9d2787eaed51d12237eafdfe7c5f6077`, Q8_0 GGUF | `57f1fd00f0013a2be96aa79b857391f27e23df5b5f847072b524c897e24d0361` |
| `qwen-xml.jinja` | unsloth/Qwen3.5-4B-GGUF, revision `e87f176479d0855a907a41277aca2f8ee7a09523`, Q4_K_M GGUF | `7f0e529032c25183bcd66c7f238da2d377f43be754a94e2725a58c4e16d2ed67` |
| `qwen38-xml.jinja` | Existing local Qwen3.8-27B-Q8_0 GGUF; conversion revision unavailable | `c3cf9e34abf4f9e36c2d72165aa9c132d3e2a725b6c2586aaa3a8af9d7a81041` |
| `llama3-json.jinja` | Existing local Llama-3.2-3B-Instruct-bf16 GGUF | `5816fce10444e03c2e9ee1ef8a4a1ea61ae7e69e438613f3b17b69d0426223a4` |
| `llama31-json.jinja` | Existing local Llama-3.1-8B-Instruct-bf16 GGUF; conversion revision unavailable | `e10ca381b1ccc5cf9db52e371f3b6651576caee0a630b452e2816b2d404d4b65` |
| `gpt-oss-harmony.jinja` | Existing local gpt-oss-20b-bf16 GGUF; matches openai/gpt-oss-20b `chat_template.jinja` at revision `6cee5e81ee83917806bbde320786a8fb61efebee` | `a4c9919cbbd4acdd51ccffe22da049264b1b73e59055fa58811a99efbd7c8146` |

Original template sources retain their respective model licenses: Qwen3/Qwen3.5 and
GPT-OSS use Apache 2.0; the Llama references use the respective Llama 3.1/3.2 licenses.
The local Qwen3.8 template is retained as a protocol reference from the configured model.

`Create-ToolFixtures.py` uses **Jinja2 3.1.6** to independently render initial,
call/result replay, and history-only prompts for every template. The date is fixed
to 2026-10-29 (the Llama 3.1 template retains its own fixed default date). Its `tojson`
filter returns plain, sorted, ASCII/HTML-safe JSON strings, avoiding web-oriented
Markup concatenation that would escape Harmony frame tokens. The provider implements
this serialization independently. `request.json` records typed declarations, arguments,
reasoning and structured results. Regenerate the 18 `.prompt` snapshots with:

```powershell
python tests/LLama.Tests/Fixtures/tool-profiles/Create-ToolFixtures.py
```

`models.json` pins all four native gate fixtures by filename, byte length and SHA-256.
The Qwen models also have repository revisions. The existing Llama and GPT-OSS GGUFs
are pinned by file hash because their local conversion revisions are unavailable.
The Qwen XML gate reuses Phase 3's model with vision disabled; it needs no projector.
LLamaSharp/backend versions remain **0.30.0**, with llama.cpp revision
`c0c7e147e7efa6c5858754b47259ba4880f8a906`.

The native gate discovers these files under `LLAMA_MODELS_PATH`. To acquire the new
1,834,426,016-byte Qwen JSON fixture under the configured catalog:

```powershell
./tests/LLama.Tests/Fixtures/tool-profiles/Download-QwenJsonFixture.ps1 -Destination E:/Models/LMStudio/qwen/Qwen3-1.7B
```

Missing files or differing hashes fail the gate. Discovery and unit tests never download
models. Native acceptance uses an 8,192-token context, full GPU layer offloading,
temperature 0 and seed 42; tests exercise both response modes and all supported tool modes.
