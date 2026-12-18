# Which stat comes from where (Under the hood view)

AI Monitor shows only what an engine reports itself. If an engine doesn't report a stat, its dial is hidden; AI
Monitor never estimates a value and shows it as real. Checked 16 Dec 2026 against Strata 0.1.79, Basalt v0.7.3,
llama.cpp b13053 and Ollama 0.40.21.

| Stat | Strata | Basalt | llama.cpp | Ollama |
|---|---|---|---|---|
| Expert hit % (big dial) | `/metrics` request `hit_rate`; also the engine log "decode expert cache hit rate" | `/metrics` request `hit_rate` | not reported (hidden) | not reported (hidden) |
| Read over PCIe | `/metrics` `pcie_share` | `/metrics` `pcie_share` | – | – |
| MTP accept (accepted / drafted) | `/metrics` `drafts_accepted` / `drafts_offered`; also the engine log | `/metrics` drafts (timings `draft_n`) | reply timings `draft_n_accepted` / `draft_n`, only when speculative decoding is on | not reported (hidden) |
| KV hit % | engine log only ("KV streaming: …% of N block reads hit VRAM") | not reported (hidden) | not reported (hidden) | not reported (hidden) |
| Experts on the card vs only in RAM | `/metrics` engine `expert_slots` / `experts` | `/metrics` `expert_slots` (GPU) / `expert_total` | – | – |
| Expert cache and arena sizes | `/metrics` `expert_cache_mib`, `arena_mib` | `/metrics` `vram_parts` (experts, kv, other) | – | – |
| PLE table in RAM | engine start-up log ("--ple-io ram … the table is X GiB", "locked in RAM") | – | – | – |
| KV cells on the card, K/V in RAM | engine start-up log ("KV streaming: A of B cells … in X GiB of pinned RAM") | `vram_parts.kv` | – | – |
| MTP draft layer size | engine start-up log ("strata mtp: draft layer loaded … MiB of VRAM") | – | – | – |
| VRAM free once loaded (engine's count) | `/metrics` `vram_free_mib` and start-up log | – | – | – |
| Model on the card vs in RAM | from the expert counts | from `vram_parts` | – | `/api/ps` `size` / `size_vram` |
| CPU workers, MTP window, lookup | `/metrics` `pool_workers`, `spec`, `mtp_max`, `lookup` | `/metrics` | – | – |
| CUDA version | `BUILD.json` next to the engine's exe | – | – | – |
| Version, context, KV type, preset | `/metrics` and the launch preset | `/metrics` | `/props` | `/api/version`, `/api/ps` |
| Last real reply: prefill, decode, tokens, times | per-request stats (engine-reported) | per-request stats | reply `timings` | reply `eval_*` counts and durations |
| VRAM headroom (live) | measured by AI Monitor (NVIDIA NVML), for every engine | ← | ← | ← |

"Last real reply" and "Recent decode band" count only real replies (chats and other apps), not tests or benchmarks.
One-token warm-ups are skipped, and the decode band leaves out replies under 16 tokens.

**When an engine update renames or drops a stat:** AI Monitor remembers which stats each engine version reported
(`engine-stats-format.json` in its data folder). If a stat that the old version reported is missing after an update,
its dial or row is hidden, with a short note naming the stat and both versions. A value outside its possible range
(for example, a hit rate above 100%) is treated as not reported.
