# Moving the questionnaires from Qualtrics to VERA

**Status: built, switched off, not IRB approved.** Participants still get the approved Qualtrics flow. Do these in order.

## 1. IRB modification

Both consent forms say Qualtrics administers consent and questionnaires, and that VERA receives eligibility confirmation without individual questionnaire answers. Both sentences have to change. The headset draft surveys also remove items, which is a change to the instruments.

## 2. VERA portal

| Portal item | What to put there |
|---|---|
| Consent form | The newly approved consent wording, including the 18+ check |
| Pre-VR | `tools/vera/questionnaires/headset_draft/irb_pre_study.vqf` |
| Mid-VR | Leave empty. The app asks M1-M4 inside the headset |
| Post-VR | `tools/vera/questionnaires/headset_draft/irb_post_study.vqf` |

The drafts differ from the approved files:

- **Pre-study:** P9 removed (browser only).
- **Post-study:** B1-B4 and T3 removed (browser only); AI0-AI2 and the "AI docent" answer choices removed, since no docent is built. If the docent is built, put those back.

## 3. The app

Set `StudyProtocol.SurveysOnVera` to `true`, rebuild, and upload the new build to VERA.

It applies only to sessions started from a VERA participant link:

- No Qualtrics links are offered.
- M1-M4 appear on the in-headset panel. Answers reach VERA's `StudyEvents` file as `quiz_response` rows, recorded as the number of the chosen option.
- The done screen tells the participant to stay on the page for the final questions.

Other places, such as the GitHub Pages copy, stay on Qualtrics.

## 4. Check on a headset before any participant

None of these have been tested, because they need a live VERA session:

- [ ] The pre-study questionnaire appears before the hall.
- [ ] M1-M4 appear inside the headset after the second room, and can be answered with the controllers.
- [ ] The `quiz_response` rows show up in VERA.
- [ ] The post-study questionnaire opens after finishing, without leaving the headset browser.
- [ ] Questions can be skipped. The consent form says participants may decline, and several items have no "Prefer not to answer" choice.
