# Handoff: state as of 2026-12-11

IRB 26-285, UN SDG Discovery Hall (Unity 6000.3.9f1, WebXR), hosted on the
VERA experiment "LTI". Participants must not run until the IRB modification
(VERA questionnaires, Prolific recruitment) is approved. Target launch is
about Jan 3.

## What's live

| Where | Build | Code |
|---|---|---|
| VERA (LTI experiment, draft mode) | #11, uploaded 2026-12-10 ~11:50 PT | `3cd44cb` |
| GitHub `main` | everything below is pushed | `3cd44cb` |
| GitHub Pages | deployed 2026-12-08 from `22f66b0`; none of the changes below | `22f66b0` |

The VERA files were checked by SHA-256 against the local build after upload.
Earlier builds are kept locally in `Builds/vera-build9-backup` and
`Builds/vera-build10-backup` (VERA has no rollback; restoring means uploading
an older zip again).

## Changed on 2026-12-10

1. **VERA questionnaires on** (`2ef8b37`). VERA-hosted sessions use VERA's
   Pre-VR / Mid-VR / Post-VR questionnaires instead of Qualtrics
   (`StudyProtocol.SurveysOnVera`). See `docs/VERA_SURVEY_SWITCH.md`.
2. **Mid-study rule** (`ec0cb4e`): the mid-study questions need 2 rooms
   explored and 5 minutes of exploration.
3. **Session replays** (`55d0a25`): Unity batch-renders VERA session data
   into first-person replay videos, top-down path maps and a digest CSV.
   `./scripts/unity-tasks.sh replay-videos <folder of VERA data>`. See
   `docs/SESSION_REPLAYS.md`.
4. **Mid-study questions inside VR** (`edab0cd`): in a headset, VERA's 4
   mid-study questions are asked on the hall's floating panel
   (`Vera/VeraWorldSurvey`) and sent to VERA the way VERA's own in-VR survey
   sends them. Switch: `StudyProtocol.VeraSurveysInWorld`.
5. **Final survey fix** (`edab0cd`): Finish exploring on VERA left the
   participant in VR, where VERA's Post-VR form can't be seen. It now exits
   VR after ending the session.
6. **Exhibit videos inside VR** (`3cd44cb`): videos play on the floating
   panel from hosted copies; without a copy the panel offers YouTube (leaves
   VR). See `docs/EXHIBIT_VIDEOS.md`.

## Not yet proven

None of 3-6 has run in a headset. The next full headset run from a VERA test
link should check, in order:

1. After 2 rooms and 5 minutes, the mid-study questions appear in VR; answer
   all 4.
2. The portal's Questionnaires column for that participant shows them.
3. An exhibit video shows "Loading the video..." then the YouTube option
   (no copies are hosted yet).
4. Finish exploring leaves VR and VERA's final questionnaire appears.
5. Download that participant's files from the portal and run the replay
   command on them; this is the first replay from real headset data.

VERA's draft mode keeps one test participant; starting a new test session
clears the previous one's data, so download before testing again.

## Open items

- **Video permissions**: all four exhibit videos are standard-license
  YouTube videos (2 United Nations, Helsinki's Oodi library, IFLA/ENSULIB).
  Copies need each owner's OK before going in `Builds/exhibit-videos/`.
  Until then each video waits up to 15 s before offering YouTube; that wait
  could be skipped for videos known to have no copy.
- **Web pages and the 360 tour** still leave VR (a page can't be drawn
  inside a WebXR session). Options: in-world summaries, or keep the prompt.
- **From the VERA meeting**: VERA is checking the red-screen error and
  whether it has a built-in way to show videos/PDFs in VR; the AI docent
  waits on a ChatGPT account and API key; desktop participants can't run
  through VERA.
- **IRB wording**: the protocol records head position and direction only,
  no eye tracking. The `Gaze_Samples` file name is historical.
- **Pages build** embeds no VERA token (`build-pages` strips it); redeploy
  it if the public demo should match VERA.
- **Not committed on purpose**: Unity settings drift
  (`URP_PipelineAsset`, `Very High`, `ProjectSettings`, `QualitySettings`),
  VERA's generated `VERAIV_Condition.cs` (dropped in `46fd537`), the XRI
  Spatial Keyboard sample VERA imports, and internal notes in `docs/`.

## How to build and ship

```bash
./scripts/unity-tasks.sh build-webxr     # Unity must be closed
```

Then zip `Builds/WebXR` and upload it through VERA's WebXR build upload
(what VERA > Build Upload in the editor sends), and compare the four hosted
files with the local build. Never commit `Assets/VERA/Authentication/**` or
`Assets/VERA/data` (participant data).
