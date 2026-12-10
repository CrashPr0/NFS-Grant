# Moving the questionnaires from Qualtrics to VERA

**Status: switched on (2026-12-10) at the PI team's direction, ahead of the IRB modification.** VERA-hosted sessions now use VERA's questionnaires. Do not run participants until the IRB modification is approved and the headset checks below pass.

## 1. IRB modification

Both consent forms say Qualtrics administers consent and questionnaires, and that VERA receives eligibility confirmation without individual questionnaire answers. Both sentences have to change. The headset draft surveys also remove items, which is a change to the instruments.

## 2. VERA portal

| Portal item | What to put there |
|---|---|
| Consent form | The newly approved consent wording, including the 18+ check |
| Pre-VR | `tools/vera/questionnaires/headset_draft/irb_pre_study.vqf` |
| Mid-VR | `tools/vera/questionnaires/irb_mid_study.vqf` (the app starts it after the second room) |
| Post-VR | `tools/vera/questionnaires/headset_draft/irb_post_study.vqf` |

All three were imported into the LTI experiment on 2026-12-10. The drafts differ from the approved files:

- **Pre-study:** P9 removed (browser only).
- **Post-study:** B1-B4 and T3 removed (browser only); AI0-AI2 and the "AI docent" answer choices removed, since no docent is built. If the docent is built, put those back.

VQF notes: the importer rejects a description containing `../` (the server's firewall returns 403), select-all questions use `multiple_selection` with `allowMultiple: true`, and free-text questions use `open_response` with a `config` block.

## 3. The app

`StudyProtocol.SurveysOnVera` is `true`. After changing the surveys on the portal, run VERA > Surveys in Unity (it writes `Assets/VERA/Surveys`), rebuild, and upload the new build to VERA.

It applies only to sessions started from a VERA participant link:

- No Qualtrics links are offered.
- Once the participant has explored two rooms and at least five minutes, the app starts VERA's Mid-VR questionnaire (`VeraSession.TryStartMidSurvey`). It opens in the headset browser and VERA returns the participant to VR when they submit. If the build has no survey named "Mid...", M1-M4 fall back to the in-headset panel.
- The done screen tells the participant to stay on the page for the final questions.

Other places, such as the GitHub Pages copy, stay on Qualtrics.

## 4. Check on a headset before any participant

None of these have been tested, because they need a live VERA session:

- [ ] The pre-study questionnaire appears before the hall.
- [ ] VERA's mid-study questionnaire opens after two rooms and five minutes, and VERA puts the participant back in VR after submitting.
- [ ] Answers to all three questionnaires show up in the VERA portal.
- [ ] The post-study questionnaire opens after finishing, without leaving the headset browser.
- [ ] Questions can be skipped. The consent form says participants may decline, and several items have no "Prefer not to answer" choice.
