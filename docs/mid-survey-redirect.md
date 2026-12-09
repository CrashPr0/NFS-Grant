# Mid-study survey: submit detection

The mid-study questions (Qualtrics `SV_doDNDZNAfePfVNI`) open in the in-page
reader when a participant is in a headset in the browser (WebXR). The reader is
**locked** for this survey: "Back to the hall", Escape and the browser's Back
are disabled until the survey reports it was submitted. (Before, closing the
reader early left no way to reopen the survey from inside VR, and the mid-study
gate never closed.)

## How submission is detected

Qualtrics' **End of Survey** redirects to a small page of ours,
`StreamingAssets/survey-done.html`, on the same site as the study:

    https://crashpr0.github.io/NFS-Grant/StreamingAssets/survey-done.html?nsf_mid=submitted

That page tells the study page, then `MidStudyCheckIn` marks the mid-study
questions complete and the reader unlocks.

- Framed in the reader: `postMessage` to the study page.
- Opened in its own tab (flat browser, "Open in new tab"): `localStorage`, which
  the study tab hears through the `storage` event.
- Safety nets, so nobody can be trapped: the Back button also comes back if
  the frame loads a second time (the redirect, wherever it points) or after two
  minutes (redirect not set up). "Open in new tab" always works.
- On another host (a VERA participant link) the framed message still works;
  the own-tab `localStorage` route does not.

`sjsu.qualtrics.com/?nsf_mid=submitted` would also unlock the reader (second
load), but only our own page reports "submitted" to the study.

## Qualtrics setup (needs the survey owner; publish afterwards)

1. Open the survey, then **Survey flow** or **Survey options -> Survey Termination**.
2. Choose **Redirect to a URL** and paste the URL above.
3. **Publish.**

Deploy the web build first so the page exists at that URL.
