# Throw trigger marker

- 2026-11-23T22:35+08:00, AI-version line (project 2191209) triggers matrix x3 throw #10.
- Purpose: C-class (sapphirerapids) census needs N>=2 rounds on locked build b12559; nine throws, zero hits (P~7.7%, past expected ~8 throws for N>=2) - boss decision (A/B) pending (briefed 2026-11-23 evening, reply requested). Throw #10 runs as overnight zero-cost sampler; EOD cadence checkpoint reached - wake cadence drops to long-interval, no further auto-triggers until boss decides or a C-class hit lands.
- Throw #9 verdicts: haswell 567, zen4 561, haswell 561 (three-check PASS x3). Cross-class score overlap stable across four consecutive throws; runtime ggml-cpu dll line remains the authoritative class key.
- No engine/corpus/scorer changes in this commit.

- 2026-12-05T23:05+08:00, throw #11: Summarize-step summary cap fix lands (root cause of shards 1/2/3 three-peat: $GITHUB_STEP_SUMMARY hit 1506k > 1024k cap; ModelBench.yml now caps at 900k). This entry is the paths-filter touch to re-trigger and verify.
