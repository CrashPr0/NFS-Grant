using System;
using System.Collections.Generic;
using UnityEngine;
using NSFGrant.Core;
using NSFGrant.Session;
using NSFGrant.Survey;

namespace NSFGrant.Interaction
{
    /// <summary>
    /// In-headset front end for the study's surveys. IMGUI (the desktop
    /// intake/quiz/ranking panels) never renders into an XR eye buffer, so
    /// in VR this draws the SAME state as a floating world-space panel and
    /// drives the SAME runners (QuizRunner / ValueRankingRunner /
    /// StudyIntake) - responses land in the event log exactly as on desktop,
    /// and a participant can even start a survey flat and finish it in VR.
    ///
    /// Selection: point either controller's laser (or your gaze) at an
    /// option and pull the trigger. The panel spawns ~1.6 m ahead at eye
    /// height and re-centres if you turn more than 60 degrees away (never
    /// head-locked, for comfort).
    ///
    /// Ending exploration in VR (there is no F10 key): point at the
    /// "Finish exploring" tab floating low in front of you (shown once the
    /// mid-study check-in is done, or after five minutes) and pull the
    /// trigger, or hold BOTH triggers for <see cref="finishHoldSeconds"/>
    /// (any time). Either opens an "End exploring?" Yes/No confirmation.
    ///
    /// Built at runtime from primitives + the NSFGrant/UnlitTransparentColor
    /// shader already in the build; not an AttentionTarget, so it never
    /// counts as an area of interest.
    /// </summary>
    public class VRSurveyPanel : MonoBehaviour
    {
        [SerializeField] private StudyIntake intake;
        [SerializeField] private QuizRunner quiz;
        [SerializeField] private ValueRankingRunner ranking;
        [SerializeField] private MidStudyCheckIn midStudy;

        [SerializeField] private float distance = 1.6f;
        [SerializeField] private float panelWidth = 1.3f;
        [SerializeField] private float finishHoldSeconds = 2.5f;
        [SerializeField] private float maxRayDistance = 6f;

        /// <summary>True while any VR panel is shown (blocks exhibit selection).</summary>
        public static bool IsOpen { get; private set; }

        /// <summary>Debug: what the panel shows / which option is hovered (for XRDiagnostics).</summary>
        public static string DebugState { get; private set; } = "closed";

        private Camera _placedWith;

        private static readonly Color PanelColor = new Color(0.08f, 0.10f, 0.16f, 0.96f);
        private static readonly Color HeaderColor = new Color(0f, 0.62f, 0.86f, 1f);
        private static readonly Color ButtonColor = new Color(0.13f, 0.18f, 0.28f, 1f);
        private static readonly Color HoverColor = new Color(0f, 0.50f, 0.78f, 1f);
        private static readonly Color DoneColor = new Color(0.10f, 0.13f, 0.18f, 1f);
        private static readonly Color AccentColor = new Color(0.21f, 0.78f, 0.55f, 1f);

        private struct Option
        {
            public string Label;
            public bool Enabled;
            public Action OnChoose;
        }

        private class Content
        {
            public string Header = "";
            public string Counter = "";
            public float Progress = -1f;
            public string Body = "";
            public readonly List<Option> Options = new List<Option>();
            public string Signature;
            // A picture (e.g. a PDF page) in place of Body text, with the
            // options laid out as one row under it.
            public Texture Image;
            public float ImageAspect = 1.4f; // height / width
            public bool RowOptions;
            // Buttons stacked beside the picture (PDF zoom / pan).
            public readonly List<Option> SideOptions = new List<Option>();
            // Rows of small keys (the participant ID keypad), drawn between
            // the body text and Options.
            public readonly List<List<Option>> KeyRows = new List<List<Option>>();
            // Rebuilds (e.g. on each key press) keep the panel where it is.
            public bool KeepPlacement;
        }

        // Researcher-entered participant ID (native headset app only).
        // Limitation: the keypad produces uppercase A-Z and 0-9 only, since
        // the Qualtrics ID format isn't known; the read-back step shows the
        // ID exactly as it will be stored so a mismatch is caught there.
        private static readonly string[] KeypadRows =
            { "0123456789", "ABCDEFGHIJ", "KLMNOPQRST", "UVWXYZ" };
        private string _idBuffer = "";
        private bool _idConfirming;

        private Transform _root;
        private string _shownSignature;
        private readonly List<(Collider collider, Renderer renderer, Option option)> _buttons =
            new List<(Collider, Renderer, Option)>();
        private Material _panelMat, _headerMat, _buttonMat, _hoverMat, _doneMat, _accentMat, _textMat, _pageMat;
        private TMPro.TMP_FontAsset _font;

        private bool _confirmOpen;
        private float _bothTriggersSince = -1f;

        private void Awake()
        {
            if (intake == null) intake = GetComponent<StudyIntake>();
            if (quiz == null) quiz = GetComponent<QuizRunner>();
            if (ranking == null) ranking = GetComponent<ValueRankingRunner>();
        }

        // StudyIntake adds MidStudyCheckIn in its own Awake, which can run
        // after this one, so look it up when needed rather than only in Awake.
        private MidStudyCheckIn MidStudy =>
            midStudy != null ? midStudy : (midStudy = GetComponent<MidStudyCheckIn>());

        private void OnDisable()
        {
            Hide();
            HideFinishTab();
        }

        private void Update()
        {
            if (!PlatformDetector.IsXRActive)
            {
                _confirmOpen = false;
                BrowserTab.CancelPending();
                PdfBridge.Close();
                VideoBridge.Close();
                Hide();
                HideFinishTab();
                return;
            }

            PdfBridge.Tick(); // follow the PDF loader, upload a freshly drawn page
            VideoBridge.Tick();
            UpdateFinishGesture();

            Content content = BuildContent();
            // The "Finish exploring" tab, once the flow has reached that step
            // (after the mid-study check-in; StudyIntake.IsFinishDue) and with
            // no survey or browser panel in the way.
            UpdateFinishTab(content == null && intake != null && intake.IsFinishDue && !VRWebPanel.IsOpen);
            if (content == null)
            {
                Hide();
                return;
            }

            EnsureBuilt();
            // Re-place when the content changes OR the active camera changes:
            // on the first VR frame Camera.main can still be the desktop
            // camera, which put the panel in the wrong spot.
            if (content.Signature != _shownSignature)
            {
                bool firstShow = _shownSignature == null;
                Rebuild(content);
                if (firstShow || !content.KeepPlacement) PlaceInFrontOfHead();
            }
            else if (Camera.main != _placedWith)
            {
                PlaceInFrontOfHead();
            }
            else
            {
                KeepInView();
            }
            HandlePointer();
            IsOpen = true;
        }

        // ------------------------------------------------------------ content

        private Content BuildContent()
        {
            var c = new Content();
            if (_confirmOpen && intake != null && intake.IsExploring)
            {
                c.Header = "END EXPLORING?";
                c.Body = "Finish exploring the hall and continue to the final questions?";
                c.Options.Add(new Option { Label = "Yes, I'm finished", Enabled = true,
                    OnChoose = () => { _confirmOpen = false; intake.RequestFinishExploration(); } });
                c.Options.Add(new Option { Label = "No, keep exploring", Enabled = true,
                    OnChoose = () => _confirmOpen = false });
            }
            else if (NSFGrant.Vera.VeraWorldSurvey.IsActive)
            {
                AddVeraSurveyContent(c);
            }
            else if (PdfBridge.IsActive)
            {
                AddPdfContent(c);
            }
            else if (VideoBridge.IsActive)
            {
                AddVideoContent(c);
            }
            else if (BrowserTab.PendingUrl != null)
            {
                // A web page or PDF can't be shown inside an immersive
                // session, so opening one means leaving VR (see BrowserTab).
                c.Header = "OPEN THIS LINK?";
                c.Body = "It opens in the browser, which takes you out of VR for a moment. " +
                         "When you are done, choose Back to the hall, then press the VR button " +
                         "to return.";
                c.Options.Add(new Option { Label = "Open it (leave VR)", Enabled = true,
                    OnChoose = BrowserTab.ConfirmPending });
                c.Options.Add(new Option { Label = "Not now", Enabled = true,
                    OnChoose = BrowserTab.CancelPending });
            }
            else if (MidStudy != null && midStudy.AwaitingQualtrics)
            {
                // The mid-study questions (Qualtrics, in the in-page reader).
                // Drawn here, in the world, rather than as the flat page's
                // screen card, which in a headset covers one eye only.
                c.Header = "QUICK QUESTIONS";
                if (midStudy.QualtricsOpened)
                {
                    c.Body = "Finished the questions? Choose I'm done to keep exploring. " +
                             "If not, open them again - this leaves VR for a moment.";
                    c.Options.Add(new Option { Label = "I'm done - continue", Enabled = true,
                        OnChoose = midStudy.ConfirmQualtricsDone });
                    c.Options.Add(new Option { Label = "Open the questions again", Enabled = true,
                        OnChoose = () => midStudy.ReopenQualtrics(true) });
                }
                else
                {
                    c.Body = "Please pause to answer four short questions. They open in the " +
                             "browser, which takes you out of VR for a moment.";
                    c.Options.Add(new Option { Label = "Open the questions", Enabled = true,
                        OnChoose = () => midStudy.ReopenQualtrics(true) });
                }
            }
            else if (quiz != null && quiz.IsVisible)
            {
                c.Header = quiz.StageLabel;
                c.Counter = $"Q {quiz.QuestionIndex + 1} / {quiz.QuestionCount}";
                c.Progress = quiz.QuestionCount > 0 ? (quiz.QuestionIndex + 1f) / quiz.QuestionCount : 0f;
                c.Body = quiz.CurrentPrompt;
                string[] options = quiz.CurrentOptions;
                for (int i = 0; i < options.Length; i++)
                {
                    int index = i;
                    c.Options.Add(new Option { Label = options[i], Enabled = true,
                        OnChoose = () => quiz.Choose(index) });
                }
            }
            else if (ranking != null && ranking.IsVisible)
            {
                string[] values = ranking.Values;
                c.Header = "RANK YOUR VALUES";
                c.Counter = $"{ranking.RankedCount} / {values.Length}";
                c.Progress = values.Length > 0 ? (float)ranking.RankedCount / values.Length : 0f;
                c.Body = ranking.Prompt + "\nSelect in order of importance - most important first.";
                for (int i = 0; i < values.Length; i++)
                {
                    int index = i;
                    int rank = ranking.RankOf(i);
                    c.Options.Add(new Option
                    {
                        Label = rank > 0 ? $"{rank}.  {values[i]}" : values[i],
                        Enabled = rank == 0,
                        OnChoose = () => ranking.Choose(index)
                    });
                }
            }
            else if (intake != null && intake.IsConnectingToVera)
            {
                c.Header = "UN SDG DISCOVERY HALL";
                c.Body = intake.ConnectingMessage;
            }
            else if (intake != null && intake.IsAwaitingIntake && intake.UsesHeadsetKeypad)
            {
                AddKeypadContent(c);
            }
            else if (intake != null && intake.IsAwaitingIntake)
            {
                c.Header = "UN SDG DISCOVERY HALL";
                c.Body = "Please take off the headset and enter your participant ID on the " +
                         "page, then press VR again.";
            }
            else if (intake != null && intake.IsDone)
            {
                c.Header = "SESSION COMPLETE";
                c.Body = intake.DoneMessage(inHeadset: true)
                    .Replace("close this window", "remove the headset")
                    .Replace("keep this page open", "keep the headset on");
            }
            else
            {
                return null;
            }

            var sig = new System.Text.StringBuilder();
            sig.Append(c.Header).Append('|').Append(c.Counter).Append('|').Append(c.Body)
               .Append(c.Image != null ? "|img" : "");
            foreach (var o in c.Options) sig.Append('|').Append(o.Label).Append(o.Enabled ? '+' : '-');
            foreach (var o in c.SideOptions) sig.Append('|').Append(o.Label).Append(o.Enabled ? '+' : '-');
            foreach (var row in c.KeyRows)
            {
                foreach (var o in row) sig.Append('|').Append(o.Label).Append(o.Enabled ? '+' : '-');
            }
            c.Signature = sig.ToString();
            return c;
        }

        /// <summary>
        /// The researcher's participant ID keypad (native headset app), then
        /// a read-back step before the session starts.
        /// </summary>
        private void AddKeypadContent(Content c)
        {
            c.Header = "PARTICIPANT ID";
            c.KeepPlacement = true;

            if (_idConfirming && _idBuffer.Length > 0)
            {
                c.Body = $"You entered: {_idBuffer}. Is this correct?";
                c.Options.Add(new Option { Label = "Yes, start", Enabled = true,
                    OnChoose = () =>
                    {
                        _idConfirming = false;
                        intake.SubmitParticipantId(_idBuffer);
                    } });
                c.Options.Add(new Option { Label = "Re-enter", Enabled = true,
                    OnChoose = () => _idConfirming = false });
                return;
            }
            _idConfirming = false;

            c.Counter = $"{_idBuffer.Length} / {StudyIntake.MaxParticipantIdLength}";
            c.Body = "Enter the Qualtrics participant ID:\n" + _idBuffer + "_";

            bool hasText = _idBuffer.Length > 0;
            bool canType = _idBuffer.Length < StudyIntake.MaxParticipantIdLength;
            foreach (string chars in KeypadRows)
            {
                var row = new List<Option>();
                foreach (char ch in chars)
                {
                    char key = ch;
                    row.Add(new Option { Label = key.ToString(), Enabled = canType,
                        OnChoose = () => _idBuffer += key });
                }
                c.KeyRows.Add(row);
            }

            c.RowOptions = true;
            c.Options.Add(new Option { Label = "Backspace", Enabled = hasText,
                OnChoose = () => _idBuffer = _idBuffer.Substring(0, _idBuffer.Length - 1) });
            c.Options.Add(new Option { Label = "Clear", Enabled = hasText,
                OnChoose = () => _idBuffer = "" });
            c.Options.Add(new Option { Label = "Confirm", Enabled = hasText,
                OnChoose = () => _idConfirming = true });
        }

        /// <summary>
        /// A VERA questionnaire asked in the world (VeraWorldSurvey): a short
        /// intro, one question per screen (a matrix one row per screen), then
        /// a thank-you once VERA has the answers.
        /// </summary>
        private static void AddVeraSurveyContent(Content c)
        {
            c.KeepPlacement = true;
            switch (NSFGrant.Vera.VeraWorldSurvey.CurrentStep)
            {
                case NSFGrant.Vera.VeraWorldSurvey.Step.Intro:
                    int n = NSFGrant.Vera.VeraWorldSurvey.QuestionCount;
                    c.Header = "QUICK QUESTIONS";
                    c.Body = $"Please pause to answer {n} short question{(n == 1 ? "" : "s")}. " +
                             "Point at an answer and pull the trigger.";
                    c.Options.Add(new Option { Label = "Start", Enabled = true,
                        OnChoose = NSFGrant.Vera.VeraWorldSurvey.BeginQuestions });
                    break;

                case NSFGrant.Vera.VeraWorldSurvey.Step.Question:
                    int index = NSFGrant.Vera.VeraWorldSurvey.QuestionIndex;
                    int count = NSFGrant.Vera.VeraWorldSurvey.QuestionCount;
                    var q = NSFGrant.Vera.VeraWorldSurvey.Current;
                    bool selectAll = NSFGrant.Vera.VeraWorldSurvey.IsSelectAll(q);
                    c.Header = "QUICK QUESTIONS";
                    c.Counter = $"Q {index + 1} / {count}";
                    c.Progress = count > 0 ? (index + 1f) / count : 0f;
                    c.Body = NSFGrant.Vera.VeraWorldSurvey.CurrentPrompt;
                    string[] options = NSFGrant.Vera.VeraWorldSurvey.CurrentOptions;
                    for (int i = 0; i < options.Length; i++)
                    {
                        int option = i;
                        string label = options[i];
                        if (selectAll) label = (NSFGrant.Vera.VeraWorldSurvey.IsSelected(i) ? "[X]  " : "[  ]  ") + label;
                        c.Options.Add(new Option { Label = label, Enabled = true,
                            OnChoose = () => NSFGrant.Vera.VeraWorldSurvey.Choose(option) });
                    }
                    if (selectAll)
                    {
                        c.Options.Add(new Option { Label = "Next", Enabled = NSFGrant.Vera.VeraWorldSurvey.CanGoNext,
                            OnChoose = NSFGrant.Vera.VeraWorldSurvey.Next });
                    }
                    if (NSFGrant.Vera.VeraWorldSurvey.CanGoBack)
                    {
                        c.Options.Add(new Option { Label = "Back", Enabled = true,
                            OnChoose = NSFGrant.Vera.VeraWorldSurvey.Back });
                    }
                    break;

                case NSFGrant.Vera.VeraWorldSurvey.Step.Sending:
                    c.Header = "QUICK QUESTIONS";
                    c.Body = "Saving your answers...";
                    break;

                default: // Done
                    c.Header = "QUICK QUESTIONS";
                    c.Body = NSFGrant.Vera.VeraWorldSurvey.EndText;
                    c.Options.Add(new Option { Label = "Continue exploring", Enabled = true,
                        OnChoose = NSFGrant.Vera.VeraWorldSurvey.Finish });
                    break;
            }
        }

        /// <summary>
        /// The in-headset PDF reader (PdfBridge draws the page into a
        /// texture): page picture plus Previous / Next / Open in browser /
        /// Close. If the PDF can't be loaded, offers the browser reader.
        /// </summary>
        private static void AddPdfContent(Content c)
        {
            string title = PdfBridge.Title ?? "PDF";
            if (title.Length > 40) title = title.Substring(0, 40) + "...";
            c.Header = title.ToUpperInvariant();

            switch (PdfBridge.State)
            {
                case PdfBridge.Status.Ready:
                    int page = PdfBridge.Page, count = PdfBridge.PageCount;
                    c.Image = PdfBridge.Texture;
                    c.ImageAspect = (float)PdfBridge.TexHeight / PdfBridge.TexWidth;
                    c.RowOptions = true;
                    c.Counter = PdfBridge.ZoomIndex > 0
                        ? $"Page {page} / {count}  -  {PdfBridge.Zoom:0.#}x"
                        : $"Page {page} / {count}";
                    c.Progress = count > 0 ? (float)page / count : 0f;
                    bool zoomed = PdfBridge.ZoomIndex > 0;
                    c.SideOptions.Add(new Option { Label = "Zoom in", Enabled = PdfBridge.CanZoomIn,
                        OnChoose = PdfBridge.ZoomIn });
                    c.SideOptions.Add(new Option { Label = "Zoom out", Enabled = PdfBridge.CanZoomOut,
                        OnChoose = PdfBridge.ZoomOut });
                    c.SideOptions.Add(new Option { Label = "Up", Enabled = zoomed,
                        OnChoose = () => PdfBridge.Pan(0, -1) });
                    c.SideOptions.Add(new Option { Label = "Down", Enabled = zoomed,
                        OnChoose = () => PdfBridge.Pan(0, 1) });
                    c.SideOptions.Add(new Option { Label = "Left", Enabled = zoomed,
                        OnChoose = () => PdfBridge.Pan(-1, 0) });
                    c.SideOptions.Add(new Option { Label = "Right", Enabled = zoomed,
                        OnChoose = () => PdfBridge.Pan(1, 0) });
                    c.Options.Add(new Option { Label = "Previous", Enabled = page > 1,
                        OnChoose = PdfBridge.Previous });
                    c.Options.Add(new Option { Label = "Next", Enabled = page < count,
                        OnChoose = PdfBridge.Next });
                    c.Options.Add(new Option { Label = "Open in browser", Enabled = true,
                        OnChoose = OpenPdfInBrowser });
                    c.Options.Add(new Option { Label = "Close", Enabled = true,
                        OnChoose = PdfBridge.Close });
                    break;

                case PdfBridge.Status.Error:
                    c.Body = "This PDF can't be shown inside VR (it could not be loaded here). " +
                             "You can read it in the browser instead, which takes you out of VR " +
                             "for a moment.";
                    c.Options.Add(new Option { Label = "Open in browser (leave VR)", Enabled = true,
                        OnChoose = OpenPdfInBrowser });
                    c.Options.Add(new Option { Label = "Close", Enabled = true,
                        OnChoose = PdfBridge.Close });
                    break;

                default: // Loading
                    c.Body = "Loading the PDF...";
                    c.Options.Add(new Option { Label = "Close", Enabled = true,
                        OnChoose = PdfBridge.Close });
                    break;
            }
        }

        /// <summary>
        /// An exhibit video playing on the panel (VideoBridge): the picture,
        /// then Play/Pause, Restart, Close. If the hosted copy can't be
        /// played, offers the original on YouTube (leaves VR).
        /// </summary>
        private static void AddVideoContent(Content c)
        {
            string title = VideoBridge.Title ?? "Video";
            if (title.Length > 40) title = title.Substring(0, 40) + "...";
            c.Header = title.ToUpperInvariant();
            c.KeepPlacement = true;

            switch (VideoBridge.State)
            {
                case VideoBridge.Status.Ready:
                    c.Image = VideoBridge.Texture;
                    c.ImageAspect = (float)VideoBridge.TexHeight / VideoBridge.TexWidth;
                    c.RowOptions = true;
                    if (VideoBridge.LengthSeconds > 0) c.Counter = VideoBridge.Clock(VideoBridge.LengthSeconds);
                    bool playing = VideoBridge.IsPlaying;
                    c.Options.Add(new Option { Label = playing ? "Pause" : (VideoBridge.Ended ? "Play again" : "Play"),
                        Enabled = true, OnChoose = VideoBridge.TogglePause });
                    c.Options.Add(new Option { Label = "Restart", Enabled = true, OnChoose = VideoBridge.Restart });
                    c.Options.Add(new Option { Label = "Close", Enabled = true, OnChoose = VideoBridge.Close });
                    break;

                case VideoBridge.Status.Error:
                    c.Body = "This video can't play inside VR yet. You can watch it on YouTube " +
                             "instead, which takes you out of VR for a moment.";
                    c.Options.Add(new Option { Label = "Watch on YouTube (leave VR)", Enabled = true,
                        OnChoose = WatchVideoInBrowser });
                    c.Options.Add(new Option { Label = "Close", Enabled = true, OnChoose = VideoBridge.Close });
                    break;

                default: // Loading
                    c.Body = "Loading the video...";
                    c.Options.Add(new Option { Label = "Close", Enabled = true, OnChoose = VideoBridge.Close });
                    break;
            }
        }

        private static void WatchVideoInBrowser()
        {
            string url = VideoBridge.SourceUrl, title = VideoBridge.Title;
            VideoBridge.Close();
            BrowserTab.OpenReader(url, title);
        }

        private static void OpenPdfInBrowser()
        {
            string url = PdfBridge.Url, title = PdfBridge.Title;
            PdfBridge.Close();
            BrowserTab.OpenReader(url, title);
        }

        // ------------------------------------------------------------ visuals

        private void EnsureBuilt()
        {
            if (_root != null)
            {
                return;
            }
            _root = new GameObject("VRSurveyPanel").transform;
            _panelMat = MakeMaterial(PanelColor);
            _headerMat = MakeMaterial(HeaderColor);
            _buttonMat = MakeMaterial(ButtonColor);
            _hoverMat = MakeMaterial(HoverColor);
            _doneMat = MakeMaterial(DoneColor);
            _accentMat = MakeMaterial(AccentColor);
            _font = TMPro.TMP_Settings.defaultFontAsset;
            // Text must draw after the panel quads (queue 3100) or the
            // near-opaque panel would blend over it.
            _textMat = new Material(_font.material) { renderQueue = 3200 };
        }

        private void Rebuild(Content c)
        {
            for (int i = _root.childCount - 1; i >= 0; i--)
            {
                Destroy(_root.GetChild(i).gameObject);
            }
            _buttons.Clear();

            const float pad = 0.06f, headerH = 0.12f, progressH = 0.012f, buttonH = 0.1f, gap = 0.022f;
            bool img = c.Image != null;
            const float imageW = 0.95f;
            float imageH = imageW * c.ImageAspect;
            float bodyH = img ? imageH : EstimateBodyHeight(c.Body);
            float optionsH = c.RowOptions ? buttonH + gap : c.Options.Count * (buttonH + gap);
            const float keyH = 0.085f, keyGap = 0.012f;
            float keysH = c.KeyRows.Count * (keyH + keyGap);
            float h = headerH + progressH + pad + bodyH + pad * 0.5f + keysH + optionsH + pad * 0.5f;
            float top = h / 2f;
            // Picture panels: content width = picture (+ side column).
            const float sideW = 0.25f, sideGap = 0.03f;
            bool side = img && c.SideOptions.Count > 0;
            float cw = img ? imageW + (side ? sideGap + sideW : 0f) : 0f;
            float w = img ? cw + pad : panelWidth;

            Quad("Panel", new Vector3(0f, 0f, 0.01f), new Vector2(w, h), _panelMat);
            Quad("Header", new Vector3(0f, top - headerH / 2f, 0f), new Vector2(w, headerH), _headerMat);
            Label(c.Header, new Vector3(-w / 2f + pad, top - headerH / 2f, -0.005f), 0.034f,
                TextAnchor.MiddleLeft, FontStyle.Bold);
            if (!string.IsNullOrEmpty(c.Counter))
            {
                Label(c.Counter, new Vector3(w / 2f - pad, top - headerH / 2f, -0.005f), 0.028f,
                    TextAnchor.MiddleRight, FontStyle.Normal);
            }

            float y = top - headerH;
            if (c.Progress >= 0f)
            {
                float p = Mathf.Clamp01(c.Progress);
                Quad("ProgressBg", new Vector3(0f, y - progressH / 2f, 0f), new Vector2(w, progressH), _doneMat);
                if (p > 0f)
                {
                    Quad("ProgressFill", new Vector3(-w / 2f + w * p / 2f, y - progressH / 2f, -0.001f),
                        new Vector2(w * p, progressH), _accentMat);
                }
            }
            y -= progressH + pad;

            if (img)
            {
                if (_pageMat == null)
                {
                    _pageMat = new Material(Shader.Find("Sprites/Default"));
                    // After the panel/option quads (3100), before the text (3200).
                    _pageMat.renderQueue = 3150;
                }
                _pageMat.mainTexture = c.Image;
                Quad("Page", new Vector3(-cw / 2f + imageW / 2f, y - imageH / 2f, -0.002f),
                    new Vector2(imageW, imageH), _pageMat);
                if (side)
                {
                    const float sideBtnH = 0.09f, sideBtnGap = 0.02f;
                    float sx = cw / 2f - sideW / 2f;
                    float sy = y - sideBtnH / 2f;
                    for (int i = 0; i < c.SideOptions.Count; i++)
                    {
                        var option = c.SideOptions[i];
                        // A little extra space after the zoom pair, before the pan buttons.
                        if (i == 2) sy -= sideBtnGap * 2f;
                        var quad = Quad("SideOption", new Vector3(sx, sy, 0f), new Vector2(sideW, sideBtnH),
                            option.Enabled ? _buttonMat : _doneMat);
                        var box = quad.AddComponent<BoxCollider>();
                        box.size = new Vector3(1f, 1f, 0.02f);
                        Label(option.Label, new Vector3(sx, sy, -0.005f), 0.022f,
                            TextAnchor.MiddleCenter, FontStyle.Normal,
                            option.Enabled ? Color.white : new Color(0.6f, 0.66f, 0.75f));
                        if (option.Enabled)
                        {
                            _buttons.Add((box, quad.GetComponent<Renderer>(), option));
                        }
                        sy -= sideBtnH + sideBtnGap;
                    }
                }
            }
            else
            {
                Label(Wrap(c.Body, 46), new Vector3(-w / 2f + pad, y, -0.005f), 0.03f,
                    TextAnchor.UpperLeft, FontStyle.Normal);
            }
            y -= bodyH + pad * 0.5f;

            if (c.KeyRows.Count > 0)
            {
                // Keypad: a 10-column grid of keys, each row centred.
                const int keyCols = 10;
                float keyRowW = w - pad;
                float kw = (keyRowW - keyGap * (keyCols - 1)) / keyCols;
                foreach (var keyRow in c.KeyRows)
                {
                    float keyCy = y - keyH / 2f;
                    float startX = -(keyRow.Count * kw + (keyRow.Count - 1) * keyGap) / 2f;
                    for (int i = 0; i < keyRow.Count; i++)
                    {
                        var option = keyRow[i];
                        float cx = startX + kw / 2f + i * (kw + keyGap);
                        var quad = Quad("Key", new Vector3(cx, keyCy, 0f), new Vector2(kw, keyH),
                            option.Enabled ? _buttonMat : _doneMat);
                        var box = quad.AddComponent<BoxCollider>();
                        box.size = new Vector3(1f, 1f, 0.02f);
                        Label(option.Label, new Vector3(cx, keyCy, -0.005f), 0.03f,
                            TextAnchor.MiddleCenter, FontStyle.Normal,
                            option.Enabled ? Color.white : new Color(0.6f, 0.66f, 0.75f));
                        if (option.Enabled)
                        {
                            _buttons.Add((box, quad.GetComponent<Renderer>(), option));
                        }
                    }
                    y -= keyH + keyGap;
                }
            }

            if (c.RowOptions && c.Options.Count > 0)
            {
                // One row of buttons under the picture.
                int n = c.Options.Count;
                float rowW = img ? cw : w - pad;
                float bw = (rowW - gap * (n - 1)) / n;
                float cy = y - buttonH / 2f;
                for (int i = 0; i < n; i++)
                {
                    var option = c.Options[i];
                    float cx = -rowW / 2f + bw / 2f + i * (bw + gap);
                    var quad = Quad("Option", new Vector3(cx, cy, 0f), new Vector2(bw, buttonH),
                        option.Enabled ? _buttonMat : _doneMat);
                    var box = quad.AddComponent<BoxCollider>();
                    box.size = new Vector3(1f, 1f, 0.02f);
                    Label(option.Label, new Vector3(cx, cy, -0.005f), 0.022f,
                        TextAnchor.MiddleCenter, FontStyle.Normal,
                        option.Enabled ? Color.white : new Color(0.6f, 0.66f, 0.75f));
                    if (option.Enabled)
                    {
                        _buttons.Add((box, quad.GetComponent<Renderer>(), option));
                    }
                }
                c.Options.Clear(); // drawn; skip the vertical list below
            }

            foreach (var option in c.Options)
            {
                float cy = y - buttonH / 2f;
                var quad = Quad("Option", new Vector3(0f, cy, 0f), new Vector2(w - pad * 2f, buttonH),
                    option.Enabled ? _buttonMat : _doneMat);
                // Thin box so laser/gaze rays hit it reliably.
                var box = quad.AddComponent<BoxCollider>();
                box.size = new Vector3(1f, 1f, 0.02f);
                Label(Wrap(option.Label, 52), new Vector3(-w / 2f + pad * 1.8f, cy, -0.005f), 0.026f,
                    TextAnchor.MiddleLeft, FontStyle.Normal,
                    option.Enabled ? Color.white : new Color(0.6f, 0.66f, 0.75f));
                if (option.Enabled)
                {
                    _buttons.Add((box, quad.GetComponent<Renderer>(), option));
                }
                y -= buttonH + gap;
            }

            _shownSignature = c.Signature;
            _root.gameObject.SetActive(true);
        }

        private GameObject Quad(string name, Vector3 localPos, Vector2 size, Material mat,
            Transform parent = null)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent != null ? parent : _root, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = new Vector3(size.x, size.y, 1f);
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go;
        }

        private void Label(string text, Vector3 localPos, float lineHeight, TextAnchor anchor,
            FontStyle style, Color? color = null, Transform parent = null)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent != null ? parent : _root, false);
            go.transform.localPosition = localPos;
            // TextMeshPro (SDF): crisp in the headset. fontSize = lineHeight
            // x 10 matches the old TextMesh sizing (see DiscoveryHallBuilder).
            var tm = go.AddComponent<TMPro.TextMeshPro>();
            tm.font = _font;
            tm.fontSharedMaterial = _textMat;
            tm.fontSize = lineHeight * 10f;
            tm.fontStyle = style == FontStyle.Bold ? TMPro.FontStyles.Bold : TMPro.FontStyles.Normal;
            tm.color = color ?? Color.white;
            tm.richText = false;
            tm.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            tm.overflowMode = TMPro.TextOverflowModes.Overflow;
            tm.rectTransform.sizeDelta = Vector2.zero;
            switch (anchor)
            {
                case TextAnchor.MiddleRight: tm.alignment = TMPro.TextAlignmentOptions.Right; break;
                case TextAnchor.UpperLeft: tm.alignment = TMPro.TextAlignmentOptions.TopLeft; break;
                case TextAnchor.MiddleCenter: tm.alignment = TMPro.TextAlignmentOptions.Center; break;
                default: tm.alignment = TMPro.TextAlignmentOptions.Left; break; // MiddleLeft
            }
            tm.text = text;
        }

        private static float EstimateBodyHeight(string body)
        {
            int lines = 0;
            foreach (string para in (body ?? "").Split('\n'))
            {
                lines += Mathf.Max(1, Mathf.CeilToInt(para.Length / 46f));
            }
            return Mathf.Max(0.08f, lines * 0.036f);
        }

        private static string Wrap(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (string para in text.Split('\n'))
            {
                int lineLen = 0;
                foreach (string word in para.Split(' '))
                {
                    if (lineLen > 0 && lineLen + word.Length + 1 > maxChars)
                    {
                        sb.Append('\n');
                        lineLen = 0;
                    }
                    else if (lineLen > 0)
                    {
                        sb.Append(' ');
                        lineLen++;
                    }
                    sb.Append(word);
                    lineLen += word.Length;
                }
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        private static Material MakeMaterial(Color color)
        {
            var shader = Shader.Find("NSFGrant/UnlitTransparentColor");
            var m = new Material(shader != null ? shader : Shader.Find("Sprites/Default"));
            m.SetColor("_Color", color);
            // Draw after the scene so the panel reads cleanly.
            m.renderQueue = 3100;
            return m;
        }

        private void Hide()
        {
            if (_root != null && _root.gameObject.activeSelf)
            {
                _root.gameObject.SetActive(false);
            }
            _shownSignature = null;
            IsOpen = false;
            DebugState = "closed";
        }

        // ---------------------------------------------------------- placement

        private void PlaceInFrontOfHead()
        {
            _placedWith = Camera.main;
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null) return;
            Vector3 fwd = head.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _root.position = head.position + fwd * distance + Vector3.down * 0.1f;
            // Quad faces -Z; point that side at the participant.
            _root.rotation = Quaternion.LookRotation(fwd, Vector3.up);
        }

        private void KeepInView()
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null) return;
            Vector3 toPanel = _root.position - head.position;
            toPanel.y = 0f;
            Vector3 fwd = head.forward;
            fwd.y = 0f;
            if (toPanel.sqrMagnitude < 1e-4f || fwd.sqrMagnitude < 1e-4f) return;
            // Also re-centre on a big height mismatch: on the first VR frame
            // the head can still be at the floor (tracking not applied yet),
            // which put the panel ~1.6 m too low; also covers sit/stand.
            float heightOff = Mathf.Abs(_root.position.y - (head.position.y - 0.1f));
            if (Vector3.Angle(fwd, toPanel) > 60f || toPanel.magnitude > distance * 2.5f ||
                heightOff > 0.4f)
            {
                PlaceInFrontOfHead();
            }
        }

        // ------------------------------------------------------------- input

        private void HandlePointer()
        {
            Option? hovered = null;
            Renderer hoveredRenderer = null;
            bool clicked = false;

            foreach (var pointer in FindObjectsByType<VRLaserPointer>(FindObjectsSortMode.None))
            {
                XRInputBridge.Hand hand = pointer.Hand;
                if (!XRInputBridge.IsConnected(hand)) continue;
                var ray = new Ray(pointer.transform.position, pointer.transform.forward);
                if (TryHit(ray, out var option, out var r))
                {
                    hovered = option;
                    hoveredRenderer = r;
                    clicked |= XRInputBridge.GetTriggerDown(hand);
                }
            }
            // Gaze + either trigger also works (e.g. no laser in view).
            if (hovered == null && Camera.main != null)
            {
                var gaze = new Ray(Camera.main.transform.position, Camera.main.transform.forward);
                if (TryHit(gaze, out var option, out var r))
                {
                    hovered = option;
                    hoveredRenderer = r;
                    clicked = XRInputBridge.GetTriggerDown(XRInputBridge.Hand.Right) ||
                              XRInputBridge.GetTriggerDown(XRInputBridge.Hand.Left);
                }
            }

            foreach (var b in _buttons)
            {
                b.renderer.sharedMaterial = b.renderer == hoveredRenderer ? _hoverMat : _buttonMat;
            }

            DebugState = $"open header='{_shownSignature?.Split('|')[0]}' " +
                         $"counter='{_shownSignature?.Split('|')[1]}' hover='{(hovered.HasValue ? hovered.Value.Label : "")}'";

            if (clicked && hovered.HasValue)
            {
                hovered.Value.OnChoose?.Invoke();
                XRInputBridge.SendHaptic(XRInputBridge.Hand.Right, 0.4f, 0.05f);
            }
        }

        private bool TryHit(Ray ray, out Option option, out Renderer renderer)
        {
            option = default;
            renderer = null;
            float best = maxRayDistance;
            bool found = false;
            foreach (var b in _buttons)
            {
                if (b.collider.Raycast(ray, out RaycastHit hit, best))
                {
                    best = hit.distance;
                    option = b.option;
                    renderer = b.renderer;
                    found = true;
                }
            }
            return found;
        }

        // ------------------------------------------------------ finish tab

        // A small button floating low in front of the participant once the
        // study reaches its finish step (after the mid-study check-in), so
        // ending the study never depends on knowing the hold-both-triggers
        // gesture (which works throughout). It opens the same "End
        // exploring?" confirmation. Not head-locked: it stays put and
        // re-centres when the participant turns away. Lives on the Ignore
        // Raycast layer so it never intercepts exhibit selection, gaze or
        // teleport aiming; the pointer test below hits its collider
        // directly. The collider is a trigger: the rig's CharacterController
        // collides with every layer, so a solid one stopped the participant
        // walking forward into it.
        private Transform _tab;
        private Collider _tabCollider;
        private Renderer _tabRenderer;

        private void UpdateFinishTab(bool show)
        {
            if (!show)
            {
                HideFinishTab();
                return;
            }
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null) return;

            EnsureBuilt();
            if (_tab == null) BuildFinishTab();

            if (!_tab.gameObject.activeSelf)
            {
                _tab.gameObject.SetActive(true);
                PlaceFinishTab(head);
            }
            else
            {
                Vector3 toTab = _tab.position - head.position;
                Vector3 flatToTab = new Vector3(toTab.x, 0f, toTab.z);
                Vector3 fwd = new Vector3(head.forward.x, 0f, head.forward.z);
                if (flatToTab.sqrMagnitude < 1e-4f || fwd.sqrMagnitude < 1e-4f ||
                    Vector3.Angle(fwd, flatToTab) > 75f || toTab.magnitude > 2.5f ||
                    Mathf.Abs(toTab.y + 0.55f) > 0.5f)
                {
                    PlaceFinishTab(head);
                }
            }
            HandleFinishTabPointer();
        }

        private void BuildFinishTab()
        {
            _tab = new GameObject("VRFinishTab").transform;
            _tab.gameObject.layer = 2; // Ignore Raycast
            const float w = 0.5f, h = 0.13f;
            var quad = Quad("TabButton", Vector3.zero, new Vector2(w, h), _buttonMat, _tab);
            quad.layer = 2;
            var box = quad.AddComponent<BoxCollider>();
            box.size = new Vector3(1f, 1f, 0.02f);
            box.isTrigger = true;
            _tabCollider = box;
            _tabRenderer = quad.GetComponent<Renderer>();
            Label("Finish exploring", new Vector3(0f, 0f, -0.005f), 0.03f,
                TextAnchor.MiddleCenter, FontStyle.Bold, null, _tab);
        }

        private void PlaceFinishTab(Transform head)
        {
            Vector3 fwd = head.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _tab.position = head.position + fwd * 1.1f + Vector3.down * 0.55f;
            // Quad faces -Z: aim that face at the participant, tilted up.
            _tab.rotation = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(20f, 0f, 0f);
        }

        private void HandleFinishTabPointer()
        {
            bool hovered = false, clicked = false;
            foreach (var pointer in FindObjectsByType<VRLaserPointer>(FindObjectsSortMode.None))
            {
                XRInputBridge.Hand hand = pointer.Hand;
                if (!XRInputBridge.IsConnected(hand)) continue;
                var ray = new Ray(pointer.transform.position, pointer.transform.forward);
                if (_tabCollider.Raycast(ray, out _, maxRayDistance))
                {
                    hovered = true;
                    clicked |= XRInputBridge.GetTriggerDown(hand);
                }
            }
            if (!hovered && Camera.main != null)
            {
                var gaze = new Ray(Camera.main.transform.position, Camera.main.transform.forward);
                if (_tabCollider.Raycast(gaze, out _, maxRayDistance))
                {
                    hovered = true;
                    clicked = XRInputBridge.GetTriggerDown(XRInputBridge.Hand.Right) ||
                              XRInputBridge.GetTriggerDown(XRInputBridge.Hand.Left);
                }
            }

            _tabRenderer.sharedMaterial = hovered ? _hoverMat : _buttonMat;
            if (clicked)
            {
                _confirmOpen = true;
                XRInputBridge.SendHaptic(XRInputBridge.Hand.Right, 0.4f, 0.05f);
            }
        }

        private void HideFinishTab()
        {
            if (_tab != null && _tab.gameObject.activeSelf)
            {
                _tab.gameObject.SetActive(false);
            }
        }

        /// <summary>Hold both triggers to open the "End exploring?" confirmation.</summary>
        private void UpdateFinishGesture()
        {
            if (intake == null || !intake.IsExploring || _confirmOpen)
            {
                _bothTriggersSince = -1f;
                return;
            }
            bool both = XRInputBridge.GetTrigger(XRInputBridge.Hand.Left) > 0.8f &&
                        XRInputBridge.GetTrigger(XRInputBridge.Hand.Right) > 0.8f;
            if (!both)
            {
                _bothTriggersSince = -1f;
                return;
            }
            if (_bothTriggersSince < 0f)
            {
                _bothTriggersSince = Time.unscaledTime;
            }
            else if (Time.unscaledTime - _bothTriggersSince >= finishHoldSeconds)
            {
                _bothTriggersSince = -1f;
                _confirmOpen = true;
            }
        }
    }
}
