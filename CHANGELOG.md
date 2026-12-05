# Changelog

## 2.1.4-beta
- Convert all four plot window corners from WCS to DCS, accounting for the current view target and validating dimensions.
- Prefer matching native PDF media orientation; improve fit-to-page direction selection.
- Reject non-top or twisted views with a PLAN World instruction instead of risking an incorrect plot window.
- Add synthetic coordinate and orientation regression tests; real PDF/physical printing verification remains incomplete.

## 2.1.3-beta
- More conservative frame recognition: double-border pairing, corner-grid evidence, overlapping and enclosing-frame suppression.
- Region-based frame teaching for blocks, polylines and line-built frames; explicit corner selection and exact negative samples.
- Scale-normalized structural matching with small margin tolerance; v3 library reads v2 without overwriting the original.
- Synthetic regression tests for beams, tables, group envelopes and learning. Existing printing workflow unchanged.
- Low-confidence outlines may require manual confirmation; cross-platform runtime verification remains incomplete.

## 2.1.2-beta
- First public release, unified PDF/paper printing, CTB/STB selection and paper matching checks.

