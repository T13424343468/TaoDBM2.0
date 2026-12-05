
## 2026-12-05: Summarize step summary cap

GitHub caps `$GITHUB_STEP_SUMMARY` at 1024k; the per-question dump reached 1506k
and aborted the Summarize step (shards 1/2/3 three-peat, run 47524769534).
ModelBench.yml now caps the assembled summary at 900k. This note also serves as
the Tools/ModelBench paths-filter touch to re-trigger the workflow and verify the fix.
