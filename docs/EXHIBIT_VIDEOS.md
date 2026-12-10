# Exhibit videos inside VR

A headset browser can only draw the 3D scene while in VR, so a YouTube page
can't appear there. Opening a video used to mean leaving VR.

Now, in a headset, an exhibit's video plays on the floating panel in the
hall, with Play/Pause, Restart and Close, as long as there is a hosted copy
of it. Without one, the panel offers "Watch on YouTube (leave VR)" as before.

## Where the copies go

`https://crashpr0.github.io/NFS-Grant/exhibit-videos/<YouTube id>.mp4`
(`StudyProtocol.ExhibitVideoBaseUrl`). GitHub Pages lets other sites load its
files, which VERA's page needs. Nothing needs rebuilding to add one:

1. Get the owner's permission (below).
2. Save the video as `Builds/exhibit-videos/<YouTube id>.mp4` (H.264 + AAC,
   720p is plenty; keep each under 95 MB). The folder is not in git.
3. `./scripts/deploy-pages.sh` publishes it with the Pages site.

## Permission first

All four videos use YouTube's standard license, so a copy needs the owner's OK
(and the IRB modification should mention it):

| Exhibit | Video | Owner | YouTube id |
|---|---|---|---|
| SDG 4 | Why Quality Education Matters | United Nations | dKip3rpuEvY |
| SDG 13 | Why Taking Action to Fight Climate Change Matters | United Nations | oSqmCNNV2dQ |
| SDG 11 | Oodi - the library of a new era | Helsingin Kulttuuri ja vapaa-aika | f3MPmnpl1lI |
| SDG 13 | IFLA Green Library Award: Thammasat University Library | ENSULIB (IFLA) | x2-hCx2bdMQ |

## Logged events

`video_open`, `video_close` (seconds open, how far it played), and
`video_unavailable` when there is no copy (the participant then sees the
YouTube option).
