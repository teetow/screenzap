# Screenzap regression suite audit

The original suite missed six deliberately broken behaviors across Crop, Rotate Right, Shift snapping, PNG Save, Censor and Replace Background. It caught a seventh that copied capture pixels from the wrong screen coordinates. Each fault was introduced separately in a disposable copy. The revised suite has a group of 20 test methods covering all seven on the isolated desktop.

## What the 470 passes covered

The baseline was commit `895659f`, after the Free Rotate fix. The isolated runner reported **470 passes and three skips**. Those 473 results came from **404 methods in 60 source files**. Each parameterized method received one assessment. The inventory records how many cases the runner actually reported for it. [Method-by-method inventory](test-audit-inventory.csv)

| Baseline assessment | Methods | Judgment |
| --- | ---: | --- |
| Keep | 305 | The assertion distinguishes a meaningful failure at the boundary being tested. This includes component contracts such as DIB row order and undo branch identity. |
| Limited | 69 | Protects a narrower behavior, overlaps another test, or bypasses part of the path its name suggests. The inventory states what can slip through. |
| Rewrite | 23 | A specific broken behavior can satisfy the assertions, or a missing prerequisite can silently pass the test. Six of these methods were strengthened or combined in this audit. |
| Retire | 4 | The test supplied its own supposed UI result, exercised a test-only setter/getter pair, or omitted the asserted outcome altogether. Removed. |
| Opt-in | 3 | Two real-model De-JPEG checks and one capture benchmark require separate runs. All three were skipped in the baseline. |

These judgments come from reviewing the exercised operations, fixtures and assertions against the behavior claimed. The seven fault experiments below give direct evidence for those specific failures. They were selected deliberately and give no estimate of the percentage of other defects the suite would catch.

## Fault experiments

| Temporary production change | Original full suite | Revised core suite |
| --- | --- | --- |
| In PNG persistence, save a copy of the base bitmap in place of the composite. | Both save tests passed. The full suite also passed on repeat. | Reopening the first PNG finds white where the dropped orange layer belongs. |
| In Crop's bitmap draw, use source origin (0, 0) with the correct selected size. | Passed. | The first wrong source pixel fails the crop test. The fixture encodes each pixel's coordinates and checks the entire image after Crop, Undo and Redo. |
| In the whole-image Rotate Right command, substitute a 270° turn for the 90° turn. | Passed. | The asymmetric corner marker lands on the wrong side. |
| In Free Rotate's Shift branch, retain the free angle instead of rounding to 15°. | Passed. | The same pointer position gives about 26.565° freely, must give 30° while Shift is held, and must return to the free angle on release. |
| In native capture, give the source blit origin (0, 0) instead of the requested bounds' origin. | Both capture modes failed on the known shadow colors. | The same two cases fail. This test was already effective. |
| In Censor Apply, include every detected region regardless of selection. | Passed. | The saved PNG contains altered pixels in the unselected region. The test uses two striped regions, a click and Enter, then decodes the PNG and checks the edit and Undo pixel by pixel. |
| In Replace Background, always allow the left edge as a color source. | Passed. | Red from an edge-touching object survives where only the blue background belongs. The test also checks the neighboring gold object and the original pixels after Undo. |

Both unmodified controls passed. In the first base-only Save run, an unrelated history persistence test failed while initializing a PNG encoder. The same fault passed the full original suite on repeat. That intermittent failure is recorded separately from detection of lost layers. All fault runs used the isolated regression runner.

## Which tests earn confidence

* **Clipboard and history.** Failed Commit exercises refused and throwing writes, preserves the dirty item and redo history, then retries. The persistence test reopens a mixed document and compares both its base and exported pixels. These cover failures a user could lose work to.
* **Image geometry.** The perspective tests label all four corners independently. The capture tests read back known source pixels. The old crop and clockwise-turn tests used uniform images and checked dimensions. All four operations can produce a correctly sized but incorrect image.
* **Input and presentation.** The arrow interaction test establishes that the grab point is on painted ink, drags it and checks the resulting coordinates. The removed layer-panel order test called `Reverse()` and appended the literal `"Background"` in its own assertion. The removed layer-toolbar test pasted, pumped messages and deselected without checking any control.

## Running the core tests

Run this from the repository root.

```powershell
.\tools\test-regressions.ps1 -Filter 'Suite=Core'
```

The 20 selected methods expand to 33 cases. They cover capture, clipboard decoding and publishing, persistence, image transforms, pointer and keyboard editing, preview, export and undo. The inventory identifies the selected baseline methods. Two new methods cover Censor export and edge-touching Replace Background. The default isolated command still runs the full suite. Its measured test execution time was under five seconds, excluding build and startup, so deleting independent edge cases would save little.

## Highest-priority gaps

1. **OCR detection.** The Censor export test supplies two region bounds so it can independently predict the output. A detector that overlooks a word could still pass. Use a known-text fixture and check that the detected bounds cover the word before applying.
2. **Native UI wiring.** Document tests can establish what happens after the host dispatches input. They cannot establish that a clipped handle can receive input from WinUI, that the layer rows were built in display order, or that focus moves from an inspector field back to the canvas. Verify these at the native boundary on an isolated desktop. The separate WinUI scripts were outside the 470 passes and were not run for this audit.
3. **Rotation and cancellation.** The right-angle tests are pixel-exact. The obtuse-angle case still checks only dimensions, and some cancellation tests check only undo availability and canvas size. Use asymmetric, partly transparent marks and compare the preview, applied pixels and canceled document independently.

After four removals, consolidation of two rotation tests into one stronger gesture test, and two new pixel-output tests, the revised full suite reported **467 passed, zero failed, three skipped**. The inventory is a snapshot of the original methods, including their dispositions where they changed.
