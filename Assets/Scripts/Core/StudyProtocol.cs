namespace NSFGrant.Core
{
    /// <summary>
    /// Switches fixed by the IRB-approved protocol (SJSU IRB 26-285,
    /// approved 2026-10-30). Changing any of these changes what the study
    /// collects, which needs an IRB modification first - so they live in
    /// code, not in Inspector fields a session could flip by accident.
    /// (The switches are static readonly rather than const so the code
    /// paths they turn off don't trip unreachable-code warnings.)
    /// </summary>
    public static class StudyProtocol
    {
        public const string IrbProtocolId = "26-285";

        /// <summary>
        /// "Eye-gaze, fixation-duration, first-fixation, and eye-scan
        /// measurements will not be collected" (Think-Aloud and Quest
        /// Measures, 10.12.26). When false: no eye tracking, and the
        /// per-frame file keeps head pose only (gaze, fixation and
        /// look-target columns are left empty), with no gaze dwell or
        /// fixation summary. Head gaze still works as a selection pointer;
        /// it just isn't recorded.
        /// </summary>
        public static readonly bool CollectGazeMeasures = false;

        /// <summary>
        /// Neither consent form lists images of the participant's view, and
        /// the application says no video recording or photography will
        /// occur, so no periodic screenshots are taken.
        /// </summary>
        public static readonly bool CollectScreenshots = false;

        /// <summary>
        /// Head movement is approved for headset sessions only. Browser
        /// sessions record exploration time and zone interactions (the event
        /// log), so no per-frame pose rows are written on a flat screen.
        /// </summary>
        public static readonly bool CollectBrowserMovement = false;

        /// <summary>
        /// Start of the ID made up for a web visitor who arrives without the
        /// consent survey's ?pid= link.
        /// </summary>
        public const string UnlinkedIdPrefix = "W-";

        /// <summary>
        /// Questionnaires on VERA instead of Qualtrics, for sessions started
        /// from a VERA participant link. Off, because the approved consent
        /// forms name Qualtrics. Turn on only after the IRB approves the
        /// change and the Pre-VR and Post-VR questionnaires are saved on the
        /// portal (docs/VERA_SURVEY_SWITCH.md). Other hosts stay on Qualtrics.
        /// </summary>
        public static readonly bool SurveysOnVera = true;

        /// <summary>
        /// In a headset, VERA's mid-study questionnaire runs on the hall's
        /// own world-space panel (Vera.VeraWorldSurvey) instead of VERA's web
        /// form, so the participant doesn't leave VR. Answers still go to
        /// VERA's questionnaire results.
        /// </summary>
        public static readonly bool VeraSurveysInWorld = true;

        /// <summary>
        /// Where hosted copies of the exhibits' YouTube videos live
        /// (&lt;YouTube id&gt;.mp4), so they play inside the headset
        /// (Core.VideoBridge). Served from the GitHub Pages site, which
        /// allows cross-origin loading. Copies are only published with the
        /// owner's permission (docs/EXHIBIT_VIDEOS.md); a video without one
        /// falls back to YouTube, which leaves VR. Empty turns this off.
        /// </summary>
        public const string ExhibitVideoBaseUrl = "https://crashpr0.github.io/NFS-Grant/exhibit-videos/";

        /// <summary>
        /// The post-exploration value-ranking task is not among the
        /// approved instruments, so it is skipped.
        /// </summary>
        public static readonly bool RunValueRanking = false;

        /// <summary>
        /// The approved protocol has no experimental conditions: everyone
        /// explores the full hall (interactive content, the optional AI
        /// docent) with no guided route, and payment requires interacting
        /// in two zones - impossible under Passive. So every session runs
        /// as Interactive; a condition from VERA or ?cond= is logged and
        /// ignored. Null restores the three-condition design.
        /// </summary>
        public static readonly StudyCondition? FixedCondition = StudyCondition.Interactive;

        /// <summary>
        /// A zone counts as "explored" for the mid-study questionnaire
        /// trigger after this much time inside it, or after interacting
        /// with information in it.
        /// </summary>
        public const float ZoneExploredSeconds = 30f;

        /// <summary>
        /// The mid-study questions also wait for this much exploration, as
        /// described to VERA (Dec 9): at least five minutes of exploration
        /// and two distinct SDG zones, both required.
        /// </summary>
        public const float MidStudyMinExplorationSeconds = 300f;

        /// <summary>
        /// Browser payment threshold from the consent form: at least five
        /// minutes of active exploration. Logged, not enforced.
        /// </summary>
        public const float PaymentMinExplorationSeconds = 300f;
    }
}
