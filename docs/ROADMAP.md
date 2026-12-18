# Roadmap

**First:** Apply to SignPath (first release done), for free code signing.

What's planned after 1.5.0 Beta. Nothing here is built yet, and the order can change with what people report.
Ideas and votes are welcome in the [issues](https://github.com/tiredsapps/tireds-ai-monitor/issues).

## Next: the first update after 1.5.0

### "How will you use it?" in the Shootout
The fastest engine depends on how you use it, so the Shootout will ask first and test that:

| Choice | What it measures |
|---|---|
| **Solo chat** | one conversation at a time: writing speed and first-word time (what the Shootout does today) |
| **Long documents** | big prompts (pasting a report, a book chapter, a codebase): reading speed and first-word time at long context |
| **Many requests at once** | several apps or people at the same time: a **concurrency test** (2, 4, 8… requests in parallel) measuring total tokens a second and how long each one waits |

The winner can change between these. Batching engines can pull ahead when many requests run at once, even if they're
slower for one chat. One user's 2-GPU setup is an example: Basalt won the "many at once" case there.
Results will say which choice they were measured for, so they can't be mixed up.

### Multi-GPU support
Every graphics card shown on its own: temperature, load, VRAM and power per card, on the dashboard and in the
Shootout's PC line, instead of only the first card. Where the engine reports it, HOOD shows which card holds what.

### Per-slot view and expert-hit heatmap in HOOD
- **Per-slot view:** when an engine serves several requests at once, one row per slot (which app or chat, prompt
  progress, writing speed, how much of the context it's using), from the engine's own slot report.
- **Expert-hit heatmap:** for mixture-of-experts models, a grid of experts by layer showing how often each one is used
  and whether it's on the card or in RAM, for engines that report it. A heatmap is never estimated: engines that don't
  report it get no heatmap.

## Later
- Code signing, so Windows and antivirus programs stop warning about an unknown publisher.
- Checks against more engines on real installs (LM Studio, KoboldCpp, vLLM, SGLang).
