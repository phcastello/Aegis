# wake-music bench

Measures how the shipped wake-word detector behaves with music, shower water and wind, with and
without echo cancellation. Synthetic voices and openly licensed music only; nothing private is read.
Data, models, builds and results live outside the repository (a bench directory, `BENCH` below).

Order of work:

1. `build_native.sh` builds `libaegis_microwakeword.so` (and `libaegis_aec3.so`) from the current source;
   `build_aec_batch.sh` compiles the APK's Kotlin external-media processor for host replay.
2. `parity.py` is the gate: pinned hashes, new build equals the older host library, and agreement with an
   independent LiteRT + pymicro-features reference. Do not measure before it passes.
3. `gen_voices.py` (voices outside the training set; `--train-voices` makes a control set that is NOT
   independent), `fetch_music.py` (Wikimedia Commons, licences recorded in `licences.json`).
4. `run_grid.py --exp screen|screen_pc` picks the clips the detector hears in a clean room, then the
   experiments (`base`, `ideal`, `duck`, `aec`, `noroom`, `pc_*`); `neg_stream.py` counts false accepts per hour.
5. `report.py` writes the tables and charts; `test_levels.py` and `verify.py` recheck the numbers independently.

`sim.py` documents every acoustic assumption (room responses, speaker model, levels at the microphone over
the word span). `wake_lib.py` holds the product cascade (primary 0.5 mean-of-5, verifier 0.0692 on
[event-40000, event+2560]), the desktop detector and the AEC bridge.
