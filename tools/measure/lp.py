import json, time, urllib.request, sys
def call(stream, lp, n=120, prompt="In one sentence: what year did the Eiffel Tower open, and how tall is it?"):
    body={"model":"x","stream":stream,"max_tokens":n,"temperature":0.7,"reasoning_effort":"off","chat_template_kwargs":{"enable_thinking":False},
          "messages":[{"role":"user","content":prompt}]}
    if stream: body["stream_options"]={"include_usage":True}
    if lp: body["logprobs"]=True; body["top_logprobs"]=3
    req=urllib.request.Request("http://127.0.0.1:8080/v1/chat/completions",json.dumps(body).encode(),{"Content-Type":"application/json"})
    t=time.time()
    r=urllib.request.urlopen(req)
    if not stream: return json.load(r), time.time()-t
    chunks=[json.loads(l[5:]) for l in (x.decode().strip() for x in r) if l.startswith("data:") and not l.endswith("[DONE]")]
    return chunks, time.time()-t
d,_=call(False,True)
c=d["choices"][0]
print("non-stream keys:", list(c.keys()), "| logprobs:", json.dumps(c.get("logprobs"))[:600])
ch,_=call(True,True)
with_lp=[x for x in ch if x.get("choices") and x["choices"][0].get("logprobs")]
print("stream chunks:",len(ch),"with logprobs:",len(with_lp)); print(json.dumps(with_lp[:2])[:700] if with_lp else json.dumps(ch[2])[:400])
