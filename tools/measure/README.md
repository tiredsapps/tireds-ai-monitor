# Measuring scripts (10 Dec 2026)
Run against the AI on 127.0.0.1 (Strata on :8080, SwarmUI on :7801), with Python 3.12: `py -3.12 -I <script>`.
- `speed.py [N]`: writing speed, N runs of 500-token answers (vision on/off comparison: 184 vs 181-188 tok/s).
- `lp.py`: does the engine return logprobs (streamed and not)?
- `lpspeed.py`, `lpab.py`: speed and MTP drafting with logprobs off/on (187 -> 139 tok/s). `lpab.py` reuses `lpspeed.py` (same folder).
- `vision.py IMAGE "question"`: ask our build about a picture (Strata vision).
- `kontext.py SRC "change" OUT`: a Flux Kontext edit through SwarmUI's API.
