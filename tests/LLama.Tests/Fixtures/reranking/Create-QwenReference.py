"""Regenerate Qwen prompt/token expectations using the pinned author tokenizer (no weights)."""
import json
from pathlib import Path
from urllib.request import urlopen
from tokenizers import Tokenizer

model_id = "Qwen/Qwen3-VL-Reranker-2B"
revision = "4bd860ac4f15ad1897a214615cccc700f8f71818"
tokenizer = Tokenizer.from_str(urlopen(
    f"https://huggingface.co/{model_id}/resolve/{revision}/tokenizer.json"
).read().decode("utf-8"))
prefix = '<|im_start|>system\nJudge whether the Document meets the requirements based on the Query and the Instruct provided. Note that the answer can only be "yes" or "no".<|im_end|>\n<|im_start|>user\n'
suffix = '<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n'
default = 'Given a web search query, retrieve relevant passages that answer the query'
cases = []
for query, document, instruction in [
    ('What is a panda?', 'The giant panda is a bear species endemic to China.', None),
    ('What is a panda?', 'A bicycle has two wheels.', None),
    ('What is a panda?', 'Pandas eat mostly bamboo. ' * 25, None),
    ('Query {document} café 中文', 'Document {query} 😊', 'Find the document answering this question'),
]:
    body = f'<Instruct>: {instruction or default}\n<Query>: {query}\n<Document>: {document}'
    tokens = [token for part in (prefix, body, suffix)
              for token in tokenizer.encode(part, add_special_tokens=False).ids]
    cases.append(dict(query=query, document=document, instruction=instruction,
                      prompt=prefix + body + suffix, tokens=tokens))
output = dict(model=model_id, revision=revision,
              tokenizer='Hugging Face tokenizers', addSpecialTokens=False,
              segmentation=['prefix', 'body', 'suffix'], cases=cases)
Path(__file__).with_name('qwen3-reference.json').write_text(
    json.dumps(output, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
