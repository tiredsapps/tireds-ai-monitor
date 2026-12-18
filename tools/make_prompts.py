"""Build AI Monitor's fixed benchmark prompts from a public-domain book, sized with the model's own tokenizer.

usage: python -I make_prompts.py BOOK.txt LLAMA_TOKENIZE.exe MODEL.gguf OUT_DIR

Writes OUT_DIR/{short,medium,long,verylong}.txt and manifest.json (target and measured tokens, sha256).
Run once: the files are then fixed, so every benchmark uses exactly the same text. Token counts come from
llama.cpp's llama-tokenize on our own GGUF (the same vocabulary Strata serves), within 1% of the target."""
import hashlib, json, os, re, subprocess, sys, tempfile

book, tokenizer_exe, gguf, out = sys.argv[1:5]
text = open(book, encoding="utf-8").read()
a = text.index("*** START OF THE PROJECT GUTENBERG EBOOK"); a = text.index("\n", a) + 1
b = text.index("*** END OF THE PROJECT GUTENBERG EBOOK")
body = text[a:b].strip().replace("\r\n", "\n")

HEAD = "Below is an excerpt from Pride and Prejudice by Jane Austen (public domain).\n\n<excerpt>\n"
TAIL = "\n</excerpt>\n\nIn about 200 words, summarise what happens in this excerpt."


def count(s):
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".txt", delete=False, newline="\n") as f:
        f.write(s)
        path = f.name
    try:
        r = subprocess.run([tokenizer_exe, "-m", gguf, "-f", path, "--show-count", "--log-disable", "--ids"],
                           capture_output=True, text=True, encoding="utf-8", errors="replace")
        m = re.search(r"Total number of tokens: (\d+)", r.stdout + r.stderr)
        if not m:
            sys.exit("llama-tokenize gave no count:\n" + (r.stderr or r.stdout)[-800:])
        return int(m.group(1))
    finally:
        os.unlink(path)


def cut(nchars):
    """Excerpt of about nchars, ending at a paragraph (or sentence) boundary so the text reads cleanly."""
    if nchars >= len(body):
        return body
    end = body.rfind("\n\n", 0, nchars)
    if end < nchars * 0.97:
        end = max(body.rfind(". ", 0, nchars) + 1, int(nchars * 0.97))
    return body[:end].rstrip()


total = count(body)
ratio = len(body) / total
print(f"book body: {len(body):,} chars, {total:,} tokens ({ratio:.2f} chars/token)")
sizes = {"short": 500, "medium": 20_000, "long": 50_000, "verylong": 100_000}
os.makedirs(out, exist_ok=True)
man = {"source": "Project Gutenberg eBook #1342, Pride and Prejudice by Jane Austen (public domain)",
       "source_file": os.path.basename(book), "tokenizer": f"llama-tokenize on {os.path.basename(gguf)}",
       "note": "tokens = the user message text; the chat template adds a few more", "prompts": {}}
for name, target in sizes.items():
    nchars = int(target * ratio)
    for _ in range(6):
        p = HEAD + cut(nchars) + TAIL
        n = count(p)
        if abs(n - target) <= target * 0.01:
            break
        nchars = int(nchars * target / n)
    with open(os.path.join(out, name + ".txt"), "w", encoding="utf-8", newline="\n") as f:
        f.write(p)
    man["prompts"][name] = {"target_tokens": target, "tokens": n, "chars": len(p),
                            "sha256": hashlib.sha256(p.encode("utf-8")).hexdigest()}
    print(f"{name:9s} target {target:>7,}  measured {n:>7,}  chars {len(p):>8,}")
with open(os.path.join(out, "manifest.json"), "w", encoding="utf-8") as f:
    json.dump(man, f, indent=1)
