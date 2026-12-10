# Session replays from VERA data

Turns participant sessions recorded on VERA into videos you can watch, with no screen recording during the study.

## What VERA already records

The build on VERA records, in each headset session:

| VERA file | What the replay uses |
|---|---|
| `Experiment_Telemetry` | Head and both controllers, every frame (VERA's own log) |
| `Gaze_Samples` | Head position and direction about 10 times a second (backup if telemetry is missing). Under IRB 26-285 this holds no eye gaze. |
| `StudyEvents` | Rooms entered, exhibits opened, surveys; becomes the captions |

Desktop sessions record no movement (`StudyProtocol.CollectBrowserMovement` is off), so they can't be replayed and are listed as skipped.

## Making the videos

1. In the VERA portal, download the participants' data files (any folder layout works; a folder per participant is fine).
2. Close Unity, then run:

   ```bash
   ./scripts/unity-tasks.sh replay-videos ~/Downloads/vera-data
   ```

   Or in Unity: **NSF Grant > Analysis > Render Session Replays...** and pick the folder.

Output goes to `replays/` inside that folder:

- `<pID>_replay.mp4`: what the participant saw, in their own room layout, with a bar showing time and room, captions for each action, and a subtitle track.
- `<pID>_path.png`: top-down map of their walk (green start, red end).
- `sessions_digest.csv`: one row per session (duration, metres walked, rooms visited, time per room, exhibits opened, whether the mid-study questions were done).

Options (append to the command): `-replaySpeed 4` for a 4x digest, `-replayFps 10`, `-replaySize 1920x1080`, `-replayOnly P23`, `-replayMaxSeconds 60` for a quick check.

A 30-minute session at normal speed renders in a few minutes. Needs ffmpeg (`brew install ffmpeg`).

## Limits

- The replay shows the scene as built now. Panels that opened during the session (exhibit details, the browser, surveys) are not drawn; the captions say when they opened.
- It uses head position, not eye gaze.
- Sessions are matched across files by the `pID` column, so files from several participants can sit in one folder.
