using System;
using System.Collections;
using UnityEngine;
using NSFGrant.Core;
using NSFGrant.Logging;
using NSFGrant.Survey;
using NSFGrant.UI;
using NSFGrant.Vera;

namespace NSFGrant.Session
{
    /// <summary>
    /// Participant intake and session flow, so the same build runs unattended
    /// for the self-paced web sample and assisted in the LTI Lab:
    ///
    ///   Intake -> pre-quiz -> exploration (mid-study check-in pops up
    ///   after the second explored zone) -> ("Finish exploring" button
    ///   or F10) -> post-quiz -> done
    ///
    /// The quizzes are the IRB 26-285 approved SDG Knowledge Test
    /// (ApprovedInstruments; R1-R3 pre only, K1-K3 pre and post) and the
    /// Mid-Study Questionnaire (MidStudyCheckIn). The value ranking is not
    /// an approved instrument and is skipped (StudyProtocol.RunValueRanking).
    ///
    /// With questionnairesInQualtrics (default, per the approved consent
    /// forms) Qualtrics runs consent and the pre/post questionnaires: its
    /// pre-survey redirects here with ?pid=, the in-app pre/post test is
    /// skipped, and the done screen links to the post-survey (postSurveyUrl,
    /// {pid} filled in). In the headset the researcher opens it instead.
    ///
    /// Assignment sources, in priority order:
    ///   0. VERA, in a build connected to a VERA experiment: the participant
    ///      ID and Condition come from VERA's session (waits up to
    ///      veraWaitSeconds for it). In a VERA-hosted browser session VERA
    ///      runs the pre/post knowledge quiz as portal questionnaires, so the
    ///      in-app quiz is skipped there; the mid-study check-in still runs
    ///      in-app.
    ///   1. URL parameters on WebGL/desktop: ?pid=P123&amp;cond=guided
    ///      (cond: passive|interactive|guided or a|b|c) — recruitment links
    ///      and VERA can encode assignment directly.
    ///   2. An on-screen intake panel (desktop) for lab sessions.
    ///   3. In the native headset app (no IMGUI), the researcher enters the
    ///      Qualtrics participant ID on the in-headset keypad (VRSurveyPanel)
    ///      before the session starts; the entered ID, not a VERA-issued one,
    ///      is the study ID (see <see cref="UsesHeadsetKeypad"/>). With
    ///      requireHeadsetIdEntry off, the session instead starts immediately
    ///      with the SessionController's Inspector participant ID. Quizzes
    ///      are skipped until a world-space quiz UI exists.
    /// </summary>
    public class StudyIntake : MonoBehaviour
    {
        private enum Phase { Intake, PreQuiz, Running, PostQuiz, Ranking, Done }

        [SerializeField] private SessionController session;
        [SerializeField] private QuizRunner quiz;
        [SerializeField] private ValueRankingRunner ranking;

        [Tooltip("Key that ends exploration and opens the post-quiz (desktop).")]
        [SerializeField] private KeyCode endSessionKey = KeyCode.F10;

        [Tooltip("In a VERA-connected build, how long to wait for VERA's session " +
                 "before falling back to the Inspector/URL/intake-panel ID.")]
        [SerializeField] private float veraWaitSeconds = 20f;

        [Header("Qualtrics (IRB 26-285: consent and questionnaires)")]
        [Tooltip("Qualtrics runs consent and the pre/post questionnaires (the approved " +
                 "consent forms say so), so the in-app pre/post knowledge test is " +
                 "skipped. The in-app mid-study check-in still runs.")]
        [SerializeField] private bool questionnairesInQualtrics = true;

        [Tooltip("Qualtrics post-study survey link. {pid} is replaced with the " +
                 "participant's study ID, e.g. https://sjsu.qualtrics.com/jfe/form/SV_xxx?pid={pid}. " +
                 "Empty = the done screen tells the participant the team will send it.")]
        [SerializeField] private string postSurveyUrl = "https://sjsu.qualtrics.com/jfe/form/SV_3IDLDmGaP2AEfc2?pid={pid}";

        [Tooltip("Qualtrics mid-study questionnaire (M1-M4) link, opened in browser builds " +
                 "when the participant has explored two zones. {pid} is replaced with the " +
                 "study ID. Empty = M1-M4 run inside the app instead.")]
        [SerializeField] private string midSurveyUrl = "https://sjsu.qualtrics.com/jfe/form/SV_doDNDZNAfePfVNI?pid={pid}";

        [Tooltip("Native headset app: the researcher types the Qualtrics participant ID on an " +
                 "in-headset keypad before the session starts. Dev override: false keeps the " +
                 "old behavior of starting with the Inspector participant ID (editor testing).")]
        [SerializeField] private bool requireHeadsetIdEntry = true;

        /// <summary>Longest participant ID the keypad accepts (matches the intake panel).</summary>
        public const int MaxParticipantIdLength = 32;

        private Phase _phase = Phase.Intake;
        private string _enteredId = "";
        private bool _skipSurveys;
        private bool _confirmFinish;
        private bool _waitingForVera;
        private bool _veraSlow;
        private QuizDefinition _knowledgeTest;
        private MidStudyCheckIn _midStudy;
        private float _explorationStart;

        private void Awake()
        {
            if (session == null) session = GetComponent<SessionController>();
            if (quiz == null) quiz = GetComponent<QuizRunner>();
            if (ranking == null) ranking = GetComponent<ValueRankingRunner>();
            _knowledgeTest = ApprovedInstruments.KnowledgeTest();
            _midStudy = GetComponent<MidStudyCheckIn>();
            if (_midStudy == null) _midStudy = gameObject.AddComponent<MidStudyCheckIn>();
        }

        private void OnDestroy()
        {
            if (_knowledgeTest != null) Destroy(_knowledgeTest);
        }

        private void Start()
        {
            // On the native headset keypad path the researcher-entered
            // (Qualtrics) ID is the study ID, so don't wait for or adopt a
            // VERA-issued one; BeginWithoutVera leaves us in Intake for the keypad.
            if (UsesHeadsetKeypad && string.IsNullOrEmpty(GetUrlParameter("pid")))
            {
                BeginWithoutVera();
                return;
            }

            // An explicit ?pid= wins (e.g. testing a VERA-connected build
            // outside VERA); otherwise a connected build takes VERA's session.
            if (VeraSession.BuildConnected && string.IsNullOrEmpty(GetUrlParameter("pid")))
            {
                StartCoroutine(BeginFromVera());
                return;
            }
            BeginWithoutVera();
        }

        private IEnumerator BeginFromVera()
        {
            _waitingForVera = true;
            // On VERA's own page, carrying on without a session would lose the
            // participant's data, so wait for it there and say so when it is
            // slow. Anywhere else (a Pages link, a local test) no session is
            // coming, so give up after the wait.
            bool needsVera = VeraSession.OnVeraPage;
            float deadline = Time.realtimeSinceStartup + veraWaitSeconds;
            while (!VeraSession.IsReady && (needsVera || Time.realtimeSinceStartup < deadline))
            {
                if (needsVera && !_veraSlow && Time.realtimeSinceStartup >= deadline)
                {
                    _veraSlow = true;
                    Debug.LogWarning($"[StudyIntake] No VERA session after {veraWaitSeconds:F0}s; still waiting.");
                }
                yield return null;
            }
            _waitingForVera = false;

            if (VeraSession.IsReady)
            {
                Debug.Log($"[StudyIntake] VERA session: pID {VeraSession.ParticipantId}, " +
                          $"condition {VeraSession.Condition ?? "(not set)"}.");
                Begin(VeraSession.ParticipantId, VeraSession.Condition,
                      skipQuizzes: VeraSession.IsVeraHostedWeb);
            }
            else
            {
                Debug.LogWarning($"[StudyIntake] Connected to VERA experiment " +
                                 $"'{VeraSession.ExperimentName}', but no VERA session after " +
                                 $"{veraWaitSeconds:F0}s; continuing without VERA.");
                BeginWithoutVera();
            }
        }

        private void BeginWithoutVera()
        {
            if (PlatformDetector.IsXRActive)
            {
                if (UsesHeadsetKeypad)
                {
                    // Stay in Intake; VRSurveyPanel shows the ID keypad and
                    // calls SubmitParticipantId.
                    Debug.Log("[StudyIntake] Waiting for the participant ID from the headset keypad.");
                    return;
                }

                // Lab flow: staff set the participant ID in the Inspector.
                // Surveys run in the headset via VRSurveyPanel.
                Begin(session.ParticipantId, null, skipQuizzes: false);
                return;
            }

            string pid = GetUrlParameter("pid");
            string cond = GetUrlParameter("cond");
            if (Application.platform == RuntimePlatform.WebGLPlayer)
            {
                if (!string.IsNullOrEmpty(pid))
                {
                    RememberPid(pid);
                }
                else
                {
                    // Someone who consented, left, and came back via the bare
                    // link keeps their ID if it's recent and the session
                    // wasn't finished; otherwise a "W-" ID that can't be
                    // matched to their Qualtrics responses.
                    pid = RecentUnfinishedPid();
                    if (string.IsNullOrEmpty(pid))
                    {
                        // A browser participant is never asked to type an ID.
                        pid = StudyProtocol.UnlinkedIdPrefix + Guid.NewGuid().ToString("N").Substring(0, 8);
                        Debug.LogWarning($"[StudyIntake] No ?pid= in the link; generated {pid}.");
                    }
                    else
                    {
                        Debug.Log($"[StudyIntake] No ?pid= in the link; reusing this browser's recent ID {pid}.");
                    }
                }
            }
            if (!string.IsNullOrEmpty(pid))
            {
                Begin(pid, cond, skipQuizzes: false);
            }
            // Otherwise wait in Intake; OnGUI shows the entry panel.
        }

        // Browser-local memory of the ID (per origin, so a shared computer's
        // next person only inherits it within a day and until the study is
        // finished).
        private const string PidKey = "nsf.pid";
        private const string PidTimeKey = "nsf.pid.time";
        private const string PidDoneKey = "nsf.pid.done";
        private const long PidMaxAgeSeconds = 24 * 60 * 60;

        private static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void NSFGrantStoreSet(string key, string value);

        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern string NSFGrantStoreGet(string key);
#else
        private static void NSFGrantStoreSet(string key, string value) { PlayerPrefs.SetString(key, value); }
        private static string NSFGrantStoreGet(string key) { return PlayerPrefs.GetString(key, ""); }
#endif

        private static void RememberPid(string pid)
        {
            NSFGrantStoreSet(PidKey, pid);
            NSFGrantStoreSet(PidTimeKey, NowUnix().ToString());
            NSFGrantStoreSet(PidDoneKey, "0");
        }

        private static string RecentUnfinishedPid()
        {
            string pid = NSFGrantStoreGet(PidKey);
            if (string.IsNullOrEmpty(pid) || NSFGrantStoreGet(PidDoneKey) == "1")
            {
                return null;
            }
            if (!long.TryParse(NSFGrantStoreGet(PidTimeKey), out long t)
                || NowUnix() - t > PidMaxAgeSeconds)
            {
                return null;
            }
            return pid;
        }

        private static void MarkPidFinished()
        {
            NSFGrantStoreSet(PidDoneKey, "1");
        }

        private void Update()
        {
            switch (_phase)
            {
                case Phase.PreQuiz when quiz == null || quiz.IsComplete:
                    StartExploring();
                    break;

                case Phase.Running when Input.GetKeyDown(endSessionKey):
                    RequestFinishExploration();
                    break;

                case Phase.PostQuiz when quiz == null || quiz.IsComplete:
                    ShowRankingOrFinish();
                    break;

                case Phase.Ranking when ranking == null || ranking.IsComplete:
                    FinishSession();
                    break;
            }
        }

        /// <summary>True while the participant is exploring (between the surveys).</summary>
        public bool IsExploring => _phase == Phase.Running;

        /// <summary>
        /// True once exploring has reached the "Finish exploring" step of the
        /// flow above: the mid-study check-in is done (it comes first, and
        /// RequestFinishExploration waits for it), or the participant has
        /// explored for the consent form's five minutes without reaching a
        /// second zone, so nobody is left without a visible way out. The
        /// headset tab waits for this; the desktop button and F10 don't.
        /// </summary>
        public bool IsFinishDue =>
            IsExploring &&
            ((_midStudy != null && _midStudy.Completed) ||
             Time.unscaledTime - _explorationStart >= StudyProtocol.PaymentMinExplorationSeconds);

        /// <summary>Seconds since exploration began (0 before it does).</summary>
        public float ExplorationSeconds => IsExploring ? Time.unscaledTime - _explorationStart : 0f;

        /// <summary>True waiting for a participant ID (no ?pid= and no ID entered yet).</summary>
        public bool IsAwaitingIntake => _phase == Phase.Intake && !_waitingForVera;

        /// <summary>
        /// True when the participant ID is typed on the in-headset keypad:
        /// the native XR player, not a WebGL/WebXR browser build (which has
        /// its own page for entering the ID).
        /// </summary>
        public bool UsesHeadsetKeypad =>
            requireHeadsetIdEntry && PlatformDetector.IsXRActive &&
            Application.platform != RuntimePlatform.WebGLPlayer;

        /// <summary>
        /// Starts the session with the ID entered on the headset keypad.
        /// No-op unless the intake is waiting for an ID. Only A-Z, a-z and
        /// 0-9 are kept (case is not changed), up to <see cref="MaxParticipantIdLength"/>.
        /// </summary>
        public void SubmitParticipantId(string id)
        {
            if (_phase != Phase.Intake || _waitingForVera)
            {
                return;
            }

            var sb = new System.Text.StringBuilder();
            foreach (char ch in (id ?? "").Trim())
            {
                if (sb.Length >= MaxParticipantIdLength) break;
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    sb.Append(ch);
                }
            }
            string clean = sb.ToString();
            if (clean.Length == 0)
            {
                Debug.LogWarning("[StudyIntake] Ignoring an empty participant ID from the keypad.");
                return;
            }

            Debug.Log($"[StudyIntake] Participant ID entered on the headset keypad: {clean}");
            Begin(clean, null, skipQuizzes: false);
            StudyEventLogger.Instance?.LogEvent("participant_id_entered", "", "source=headset_keypad");
        }

        /// <summary>True while a VERA-connected build waits for VERA's session.</summary>
        public bool IsConnectingToVera => _phase == Phase.Intake && _waitingForVera;

        /// <summary>What to show while <see cref="IsConnectingToVera"/>.</summary>
        public string ConnectingMessage => _veraSlow
            ? "Still connecting to the study server. If this stays, tell the researcher, " +
              "leave VR and reload the page."
            : "Connecting to the study server...";

        /// <summary>True once the whole flow has finished.</summary>
        public bool IsDone => _phase == Phase.Done;

        /// <summary>
        /// Ends exploration and opens the post-survey (or ranking / finish):
        /// the desktop End key, and the VR "End exploring?" confirmation.
        /// </summary>
        public void RequestFinishExploration()
        {
            // The mid-study check-in finishes first; it's four quick items.
            if (_phase != Phase.Running || (_midStudy != null && _midStudy.IsShowing))
            {
                return;
            }
            _confirmFinish = false;
            StudyEventLogger.Instance?.LogEvent("exploration_end_requested", "", "");
            LogPaymentEligibility();
            if (!_skipSurveys && quiz != null)
            {
                quiz.Show("post", _knowledgeTest);
                _phase = Phase.PostQuiz;
            }
            else
            {
                ShowRankingOrFinish();
            }
        }

        /// <summary>Post-exploration value-ranking task, then finish.</summary>
        private void ShowRankingOrFinish()
        {
            if (StudyProtocol.RunValueRanking && !_skipSurveys && ranking != null)
            {
                ranking.Show();
                _phase = Phase.Ranking;
            }
            else
            {
                FinishSession();
            }
        }

        // This session's questionnaires are VERA's (StudyProtocol.SurveysOnVera).
        // No Qualtrics link is offered, and M1-M4 use the in-app panel, whose
        // answers reach VERA with the other study events.
        private bool _surveysOnVera;

        private bool UsesQualtrics => questionnairesInQualtrics && !_surveysOnVera;

        /// <summary>True when this session's questionnaires are VERA's.</summary>
        public bool SurveysOnVera => _surveysOnVera;

        private void Begin(string participantId, string conditionParam, bool skipQuizzes)
        {
            var fixedCondition = StudyProtocol.FixedCondition;
            if (fixedCondition.HasValue && StudyConditionManager.Instance != null)
            {
                StudyConditionManager.Instance.Condition = fixedCondition.Value;
                // Before StartSession, so VERA's conditions column is right
                // from the first row.
                VeraSession.SetCondition(fixedCondition.Value.ToString());
            }
            else if (!string.IsNullOrEmpty(conditionParam) &&
                     StudyConditionManager.Instance != null &&
                     TryParseCondition(conditionParam, out var condition))
            {
                StudyConditionManager.Instance.Condition = condition;
            }

            session.ParticipantId = participantId;
            // Decided once: VERA's session is closed again by the time the
            // done screen asks where the final survey is.
            _surveysOnVera = StudyProtocol.SurveysOnVera && VeraSession.IsVeraHostedWeb;
            _skipSurveys = skipQuizzes || questionnairesInQualtrics || _surveysOnVera;
            session.StartSession();

            if (fixedCondition.HasValue && !string.IsNullOrEmpty(conditionParam))
            {
                StudyEventLogger.Instance?.LogEvent("condition_ignored", "",
                    $"assigned={conditionParam};used={fixedCondition.Value}");
            }

            if (!_skipSurveys && quiz != null)
            {
                quiz.Show("pre", _knowledgeTest);
                _phase = Phase.PreQuiz;
            }
            else
            {
                StartExploring();
            }
        }

        private void StartExploring()
        {
            _phase = Phase.Running;
            _explorationStart = Time.unscaledTime;
            StudyEventLogger.Instance?.LogEvent("exploration_start", "", "");
        }

        /// <summary>
        /// The in-app half of the browser payment rule in the IRB 26-285
        /// consent: 5+ minutes exploring, information used in 2+ distinct
        /// SDG zones, M1-M4 answered or declined. (The post-survey core
        /// items are checked wherever the post-survey runs.) Logged for the
        /// team's reconciliation; nothing is withheld in-app.
        /// </summary>
        private void LogPaymentEligibility()
        {
            float explored = Time.unscaledTime - _explorationStart;
            int zones = _midStudy != null ? _midStudy.ZonesInteracted : 0;
            bool mid = _midStudy != null && _midStudy.Completed;
            bool met = explored >= StudyProtocol.PaymentMinExplorationSeconds && zones >= 2 && mid;
            StudyEventLogger.Instance?.LogEvent("payment_checkpoint", "",
                $"exploration_s={explored:F0};zones_interacted={zones};mid_survey_done={(mid ? 1 : 0)};" +
                $"in_app_requirements_met={(met ? 1 : 0)}");
        }

        private void FinishSession()
        {
            // Headset in a browser (WebXR): nothing but the scene can be seen
            // inside an immersive session, so the final survey would be
            // invisible. Leave VR and show it in the in-page reader instead
            // (no confirmation - the study is over).
            string link = PostSurveyLink;
            bool showSurvey = link != null && BrowserTab.IsSupported && PlatformDetector.IsXRActive;

            // Logged before StopSession, which closes VERA's data files.
            bool exitForVera = !showSurvey && _surveysOnVera && PlatformDetector.IsXRActive;
            if (exitForVera)
            {
                StudyEventLogger.Instance?.LogEvent("post_survey_opened", "", "source=vera_exit_vr");
            }

            session.StopSession();
            _phase = Phase.Done;
            if (Application.platform == RuntimePlatform.WebGLPlayer) MarkPidFinished();

            if (showSurvey)
            {
                StudyEventLogger.Instance?.LogEvent("post_survey_opened", "", "source=headset_auto");
                BrowserTab.OpenReader(link, "Final survey");
            }
            else if (exitForVera)
            {
                // VERA's page shows its Post-VR questionnaire once the session
                // above has finished saving, but a page can't be seen from
                // inside an immersive session, so the participant was left in
                // VR with nothing to answer. Leave VR now; the page shows the
                // done card ("stay on this page...") until VERA's form opens.
#if UNITY_WEBGL && !UNITY_EDITOR
                NSFGrant.WebXRAdapter.WebXRInput.ExitVR();
#endif
            }
        }

        private static bool TryParseCondition(string value, out StudyCondition condition)
        {
            // Letters (URL links), or any name starting like the condition -
            // covers the VERA portal's level names and abbreviations
            // ("Passive", "Passive (Ps)", "Ps", "Int", "Guid").
            string v = value.Trim().ToLowerInvariant();
            if (v == "a" || v == "ps" || v.StartsWith("pas")) { condition = StudyCondition.Passive; return true; }
            if (v == "b" || v.StartsWith("int")) { condition = StudyCondition.Interactive; return true; }
            if (v == "c" || v.StartsWith("guid")) { condition = StudyCondition.Guided; return true; }
            condition = StudyCondition.Interactive;
            return false;
        }

        /// <summary>Reads a query parameter from the launch URL (WebGL).</summary>
        private static string GetUrlParameter(string name)
        {
            string url = Application.absoluteURL;
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            int queryStart = url.IndexOf('?');
            if (queryStart < 0 || queryStart == url.Length - 1)
            {
                return null;
            }

            foreach (string pair in url.Substring(queryStart + 1).Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 &&
                    string.Equals(pair.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair.Substring(eq + 1));
                }
            }
            return null;
        }

        private void OnGUI()
        {
            if (PlatformDetector.IsXRActive)
            {
                return; // VRSurveyPanel covers intake/done in the headset
            }
            if (_phase == Phase.Intake)
            {
                if (_waitingForVera) DrawConnectingPanel();
                else DrawIntakePanel();
            }
            else if (_phase == Phase.Running)
            {
                if (_confirmFinish) DrawFinishConfirm();
                else DrawFinishButton();
            }
            else if (_phase == Phase.Done)
            {
                DrawDonePanel();
            }
        }

        private void DrawIntakePanel()
        {
            float baseUnit = StudyGuiKit.BaseUnit();

            float pad     = 30f * baseUnit;
            float headerH = 64f * baseUnit;
            float labelH  = 24f * baseUnit;
            float fieldH  = 46f * baseUnit;
            float gap     = 14f * baseUnit;
            float btnH    = 52f * baseUnit;

            float cardW = Mathf.Min(520f * baseUnit, Screen.width - 60f);
            float cardH = headerH + pad + labelH + fieldH + gap + btnH + pad;
            float cardX = (Screen.width - cardW) * 0.5f;
            float cardY = (Screen.height - cardH) * 0.5f;

            StudyGuiKit.DrawOverlay();
            StudyGuiKit.DrawCard(new Rect(cardX, cardY, cardW, cardH));
            StudyGuiKit.DrawHeader(new Rect(cardX, cardY, cardW, headerH));

            var titleStyle = StudyGuiKit.TitleStyle(baseUnit);
            GUI.Label(new Rect(cardX + pad, cardY, cardW - pad * 2f, headerH * 0.6f),
                      "UN SDG Discovery Hall", titleStyle);
            GUI.Label(new Rect(cardX + pad, cardY + headerH * 0.55f, cardW - pad * 2f, headerH * 0.45f),
                      "Study Session", StudyGuiKit.SubtitleStyle(baseUnit));

            float x = cardX + pad;
            float w = cardW - pad * 2f;
            float y = cardY + headerH + pad;

            GUI.Label(new Rect(x, y, w, labelH), "Participant ID", StudyGuiKit.BodyStyle(baseUnit));
            y += labelH;
            GUI.SetNextControlName("ParticipantIdField");
            _enteredId = GUI.TextField(new Rect(x, y, w, fieldH), _enteredId, 32, StudyGuiKit.FieldStyle(baseUnit));
            y += fieldH + gap;

            bool canStart = !string.IsNullOrWhiteSpace(_enteredId);
            var prevColor = GUI.color;
            if (!canStart) GUI.color = new Color(1f, 1f, 1f, 0.5f);
            GUI.enabled = canStart;
            if (GUI.Button(new Rect(x, y, w, btnH), "Start", StudyGuiKit.ButtonStyle(baseUnit)))
            {
                Begin(_enteredId.Trim(), null, skipQuizzes: false);
            }
            GUI.enabled = true;
            GUI.color = prevColor;
        }

        private void DrawConnectingPanel()
        {
            float baseUnit = StudyGuiKit.BaseUnit();
            float pad = 30f * baseUnit;
            float headerH = 64f * baseUnit;
            float bodyH = (_veraSlow ? 120f : 48f) * baseUnit;
            float cardW = Mathf.Min(520f * baseUnit, Screen.width - 60f);
            float cardH = headerH + pad + bodyH + pad;
            float cardX = (Screen.width - cardW) * 0.5f;
            float cardY = (Screen.height - cardH) * 0.5f;

            StudyGuiKit.DrawOverlay();
            StudyGuiKit.DrawCard(new Rect(cardX, cardY, cardW, cardH));
            StudyGuiKit.DrawHeader(new Rect(cardX, cardY, cardW, headerH));
            GUI.Label(new Rect(cardX + pad, cardY, cardW - pad * 2f, headerH),
                      "UN SDG Discovery Hall", StudyGuiKit.TitleStyle(baseUnit));
            GUI.Label(new Rect(cardX + pad, cardY + headerH + pad, cardW - pad * 2f, bodyH),
                      ConnectingMessage, StudyGuiKit.BodyStyle(baseUnit));
        }

        /// <summary>
        /// Always-visible way to end exploration on desktop/web - the F10
        /// shortcut is for staff (on Macs it's a media key; on Windows the
        /// browser takes it). Mirrors the VR "End exploring?" confirmation.
        /// </summary>
        private void DrawFinishButton()
        {
            float baseUnit = StudyGuiKit.BaseUnit();
            float margin = 20f * baseUnit;
            float w = 210f * baseUnit;
            float h = 48f * baseUnit;
            // Bottom-center: the WebXR page template's fixed-size canvas gets
            // clipped at both sides in narrow windows, never in the middle.
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - h - margin, w, h);
            StudyGuiKit.MarkHudRect(rect);
            if (GUI.Button(rect, "Finish exploring", StudyGuiKit.ButtonStyle(baseUnit)))
            {
                _confirmFinish = true;
            }
        }

        private void DrawFinishConfirm()
        {
            float baseUnit = StudyGuiKit.BaseUnit();

            float pad     = 30f * baseUnit;
            float headerH = 64f * baseUnit;
            float bodyH   = 56f * baseUnit;
            float btnH    = 52f * baseUnit;
            float gap     = 12f * baseUnit;

            float cardW = Mathf.Min(520f * baseUnit, Screen.width - 60f);
            float cardH = headerH + pad + bodyH + gap + btnH * 2f + gap + pad;
            float cardX = (Screen.width - cardW) * 0.5f;
            float cardY = (Screen.height - cardH) * 0.5f;

            StudyGuiKit.DrawOverlay();
            StudyGuiKit.DrawCard(new Rect(cardX, cardY, cardW, cardH));
            StudyGuiKit.DrawHeader(new Rect(cardX, cardY, cardW, headerH));
            GUI.Label(new Rect(cardX + pad, cardY, cardW - pad * 2f, headerH),
                      "End exploring?", StudyGuiKit.TitleStyle(baseUnit));

            float x = cardX + pad;
            float w = cardW - pad * 2f;
            float y = cardY + headerH + pad;
            GUI.Label(new Rect(x, y, w, bodyH),
                      "Finish exploring the hall and continue to the final questions?",
                      StudyGuiKit.BodyStyle(baseUnit));
            y += bodyH + gap;

            if (GUI.Button(new Rect(x, y, w, btnH), "Yes, I'm finished", StudyGuiKit.ButtonStyle(baseUnit)))
            {
                RequestFinishExploration();
            }
            y += btnH + gap;
            if (GUI.Button(new Rect(x, y, w, btnH), "No, keep exploring", StudyGuiKit.ButtonStyle(baseUnit)))
            {
                _confirmFinish = false;
            }
        }

        // No consent link: no survey is offered either (see
        // RemoteDataUploader.IsAnonymousPublicVisit).
        internal static bool IsAnonymousVisit =>
            RemoteDataUploader.FinalStatus == RemoteDataUploader.UploadStatus.NotRecorded;

        /// <summary>
        /// Completion text that reflects the web upload: participants must
        /// not close the page until their data has actually reached the
        /// study's Drive. Shared with the in-headset panel.
        /// </summary>
        /// <summary>
        /// The Qualtrics post-study link for this participant, or null when
        /// questionnaires aren't in Qualtrics or no link is set.
        /// </summary>
        public string PostSurveyLink
        {
            get
            {
                if (IsAnonymousVisit || !UsesQualtrics || string.IsNullOrWhiteSpace(postSurveyUrl))
                {
                    return null;
                }
                return postSurveyUrl.Trim().Replace("{pid}", Uri.EscapeDataString(session.ParticipantId ?? ""));
            }
        }

        /// <summary>
        /// The Qualtrics mid-study link for this participant, or null when
        /// M1-M4 should run in the app (no link, or questionnaires not in Qualtrics).
        /// </summary>
        public string MidSurveyLink
        {
            get
            {
                if (IsAnonymousVisit || !UsesQualtrics || string.IsNullOrWhiteSpace(midSurveyUrl))
                {
                    return null;
                }
                return midSurveyUrl.Trim().Replace("{pid}", Uri.EscapeDataString(session.ParticipantId ?? ""));
            }
        }

        /// <summary>
        /// Done-screen text: upload status, then where the post-study
        /// survey is when Qualtrics runs it.
        /// </summary>
        public string DoneMessage(bool inHeadset)
        {
            string message = CompletionMessage();
            if (_surveysOnVera)
            {
                // Closing now would lose VERA's final questionnaire.
                return message.Replace(" You may close this window.", "") +
                       " Please stay on this page for your final questions.";
            }
            if (IsAnonymousVisit || !questionnairesInQualtrics)
            {
                return message;
            }
            message = message.Replace(" You may close this window.", "");
            if (inHeadset)
            {
                // A browser headset run (WebXR) leaves VR and shows the survey
                // in the page; the native Quest app has no browser page, so
                // the researcher starts it.
                // The browser (WebXR) message is unchanged; only the native
                // app shows the ID so the researcher can open the post-survey.
                string idNote = $" Participant ID: {session.ParticipantId}.";
                return PostSurveyLink != null && BrowserTab.IsSupported
                    ? message + " Your final survey is opening in the browser - please continue there."
                    : message + idNote + " Please remove the headset; the researcher will open the post-survey for this ID.";
            }
            return PostSurveyLink != null
                ? message + " Please continue to the final survey."
                : message + " The study team will send you the final survey.";
        }

        public static string CompletionMessage()
        {
            switch (RemoteDataUploader.FinalStatus)
            {
                case RemoteDataUploader.UploadStatus.NotRecorded:
                    return "Thank you for visiting! This visit was not saved because it did " +
                           "not start from the study's consent form.";
                case RemoteDataUploader.UploadStatus.Uploading:
                case RemoteDataUploader.UploadStatus.Idle:
                    return "Thank you for participating! Saving your responses... " +
                           "please keep this page open.";
                case RemoteDataUploader.UploadStatus.Failed:
                    return "Thank you! We couldn't save your responses yet and are retrying. " +
                           "Please keep this page open and let the study team know.";
                default: // Done, or Disabled (lab builds keep data on the device)
                    return "Thank you for participating! Your responses have been recorded. " +
                           "You may close this window.";
            }
        }

        private void DrawDonePanel()
        {
            float baseUnit = StudyGuiKit.BaseUnit();

            float pad     = 30f * baseUnit;
            float headerH = 64f * baseUnit;
            float bodyH   = 100f * baseUnit;
            float btnH    = 52f * baseUnit;
            string link   = PostSurveyLink;

            float cardW = Mathf.Min(520f * baseUnit, Screen.width - 60f);
            float cardH = headerH + pad + bodyH + pad + (link != null ? btnH + pad : 0f);
            float cardX = (Screen.width - cardW) * 0.5f;
            float cardY = (Screen.height - cardH) * 0.5f;

            StudyGuiKit.DrawOverlay();
            StudyGuiKit.DrawCard(new Rect(cardX, cardY, cardW, cardH));
            StudyGuiKit.DrawAccentHeader(new Rect(cardX, cardY, cardW, headerH));
            GUI.Label(new Rect(cardX + pad, cardY, cardW - pad * 2f, headerH),
                      "Session Complete", StudyGuiKit.TitleStyle(baseUnit));

            var bodyStyle = StudyGuiKit.BodyStyle(baseUnit);
            GUI.Label(new Rect(cardX + pad, cardY + headerH + pad, cardW - pad * 2f, bodyH),
                      DoneMessage(inHeadset: false), bodyStyle);

            if (link != null &&
                GUI.Button(new Rect(cardX + pad, cardY + headerH + pad + bodyH + pad, cardW - pad * 2f, btnH),
                           "Continue to the final survey", StudyGuiKit.ButtonStyle(baseUnit)))
            {
                StudyEventLogger.Instance?.LogEvent("post_survey_opened", "", "source=button");
                BrowserTab.OpenInNewTab(link);
            }
        }
    }
}
