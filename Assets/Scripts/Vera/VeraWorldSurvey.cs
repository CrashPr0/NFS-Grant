using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using VERA;
using NSFGrant.Logging;

namespace NSFGrant.Vera
{
    /// <summary>
    /// Runs a VERA questionnaire on the hall's own world-space panel
    /// (VRSurveyPanel draws it, the laser pointer answers it), so the
    /// participant stays in VR. VERA's own options either leave immersive
    /// mode (runInWeb) or need an XR Origin and XRI ray interactors this
    /// scene doesn't have.
    ///
    /// Answers go to VERA exactly as VERA's in-VR survey sends them: its
    /// SurveyInterfaceIO.OutputSurveyResults (survey instance, one response
    /// per question, the Survey_Responses file), with the same answer
    /// encoding: a multiple-choice answer is the option index, a
    /// select-all answer "i, j" ("-1" for none), a matrix "a, b, c" (one
    /// column index per row).
    ///
    /// Only surveys made of those question types can run here
    /// (<see cref="CanShow"/>); others (free text, sliders, "Other" options)
    /// stay on VERA's web form.
    /// </summary>
    public static class VeraWorldSurvey
    {
        public enum Step { Intro, Question, Sending, Done }

        /// <summary>Longest wait for VERA's upload before letting the participant go on.</summary>
        private const float SendTimeoutSeconds = 20f;

        public static bool IsActive => _info != null;
        public static Step CurrentStep { get; private set; }
        public static string Title => _info != null ? _info.surveyName : "";
        public static int QuestionIndex { get; private set; }
        public static int QuestionCount => _info != null ? _info.surveyQuestions.Count : 0;
        /// <summary>Row of the current matrix question (0 for other types).</summary>
        public static int MatrixRow { get; private set; }
        public static string EndText { get; private set; }
        /// <summary>Whether VERA confirmed the upload (false while sending or if it failed / timed out).</summary>
        public static bool Uploaded { get; private set; }

        /// <summary>
        /// Replaces the upload in tests: called with the survey and its
        /// answers, returns the coroutine to wait on.
        /// </summary>
        public static Func<VERASurveyInfo, SurveyQuestionAnswer[], IEnumerator> SendOverride;

        private static VERASurveyInfo _info;
        private static Action _onDone;
        private static List<int>[] _answers; // per question: chosen indices (per row for a matrix)
        private static Runner _runner;
        private static float _openedAt;

        public static VERASurveyQuestionInfo Current =>
            _info != null && QuestionIndex < _info.surveyQuestions.Count ? _info.surveyQuestions[QuestionIndex] : null;

        public static bool IsMatrix(VERASurveyQuestionInfo q) =>
            q != null && q.questionType == VERASurveyQuestionInfo.VERASurveyQuestionType.Matrix;

        public static bool IsSelectAll(VERASurveyQuestionInfo q) =>
            q != null && q.questionType == VERASurveyQuestionInfo.VERASurveyQuestionType.Selection;

        /// <summary>True when every question is a type this panel can ask.</summary>
        public static bool CanShow(VERASurveyInfo info)
        {
            if (info == null || info.surveyQuestions == null || info.surveyQuestions.Count == 0)
            {
                return false;
            }
            foreach (var q in info.surveyQuestions)
            {
                switch (q.questionType)
                {
                    case VERASurveyQuestionInfo.VERASurveyQuestionType.MultipleChoice:
                    case VERASurveyQuestionInfo.VERASurveyQuestionType.Selection:
                        if (q.selectionOptions == null || q.selectionOptions.Length == 0 || q.allowOtherOption) return false;
                        break;
                    case VERASurveyQuestionInfo.VERASurveyQuestionType.Matrix:
                        if (q.matrixRowTexts == null || q.matrixRowTexts.Length == 0 ||
                            q.matrixColumnTexts == null || q.matrixColumnTexts.Length == 0) return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        public static void Start(VERASurveyInfo info, Action onDone)
        {
            _info = info;
            _onDone = onDone;
            _answers = new List<int>[info.surveyQuestions.Count];
            for (int i = 0; i < _answers.Length; i++) _answers[i] = new List<int>();
            QuestionIndex = 0;
            MatrixRow = 0;
            Uploaded = false;
            EndText = string.IsNullOrWhiteSpace(info.surveyEndStatement)
                ? "Thank you for answering." : info.surveyEndStatement.Trim();
            CurrentStep = Step.Intro;
            _openedAt = Time.unscaledTime;
            StudyEventLogger.Instance?.LogEvent("vera_survey_world_open", info.surveyId ?? "", info.surveyName);
        }

        public static void BeginQuestions()
        {
            if (CurrentStep == Step.Intro) CurrentStep = Step.Question;
        }

        /// <summary>The options shown for the current question (or matrix row).</summary>
        public static string[] CurrentOptions
        {
            get
            {
                var q = Current;
                if (q == null) return Array.Empty<string>();
                return IsMatrix(q) ? q.matrixColumnTexts : q.selectionOptions;
            }
        }

        /// <summary>The text to ask: the question, plus the statement for a matrix row.</summary>
        public static string CurrentPrompt
        {
            get
            {
                var q = Current;
                if (q == null) return "";
                string text = (q.questionText ?? "").Trim();
                if (IsMatrix(q)) text += "\n\n" + q.matrixRowTexts[MatrixRow].Trim();
                else if (IsSelectAll(q) && text.IndexOf("select all", StringComparison.OrdinalIgnoreCase) < 0)
                    text += "\n(Select all that apply, then Next.)";
                return text;
            }
        }

        public static bool IsSelected(int option)
        {
            if (!IsActive || CurrentStep != Step.Question) return false;
            var chosen = _answers[QuestionIndex];
            if (IsMatrix(Current)) return MatrixRow < chosen.Count && chosen[MatrixRow] == option;
            return chosen.Contains(option);
        }

        /// <summary>
        /// Picks an option: answers and moves on for a single choice or a
        /// matrix row, toggles it for select-all (Next moves on).
        /// </summary>
        public static void Choose(int option)
        {
            if (!IsActive || CurrentStep != Step.Question) return;
            var q = Current;
            var chosen = _answers[QuestionIndex];
            if (IsSelectAll(q))
            {
                if (!chosen.Remove(option)) { chosen.Add(option); chosen.Sort(); }
                return;
            }
            if (IsMatrix(q))
            {
                while (chosen.Count <= MatrixRow) chosen.Add(-1);
                chosen[MatrixRow] = option;
                if (MatrixRow + 1 < q.matrixRowTexts.Length) { MatrixRow++; return; }
            }
            else
            {
                chosen.Clear();
                chosen.Add(option);
            }
            Advance();
        }

        /// <summary>Select-all only: at least one option chosen.</summary>
        public static bool CanGoNext => IsActive && CurrentStep == Step.Question &&
                                        IsSelectAll(Current) && _answers[QuestionIndex].Count > 0;

        public static void Next()
        {
            if (CanGoNext) Advance();
        }

        public static bool CanGoBack => IsActive && CurrentStep == Step.Question && (QuestionIndex > 0 || MatrixRow > 0);

        public static void Back()
        {
            if (!CanGoBack) return;
            if (MatrixRow > 0) { MatrixRow--; return; }
            QuestionIndex--;
            var q = Current;
            MatrixRow = IsMatrix(q) ? q.matrixRowTexts.Length - 1 : 0;
        }

        private static void Advance()
        {
            MatrixRow = 0;
            if (QuestionIndex + 1 < QuestionCount)
            {
                QuestionIndex++;
                return;
            }
            Send();
        }

        /// <summary>The answers in VERA's wire format (see the class summary).</summary>
        public static SurveyQuestionAnswer[] BuildAnswers()
        {
            var result = new SurveyQuestionAnswer[QuestionCount];
            for (int i = 0; i < result.Length; i++)
            {
                var q = _info.surveyQuestions[i];
                var chosen = _answers[i];
                string answer;
                if (IsMatrix(q))
                {
                    var rows = new string[q.matrixRowTexts.Length];
                    for (int r = 0; r < rows.Length; r++) rows[r] = (r < chosen.Count ? chosen[r] : -1).ToString();
                    answer = string.Join(", ", rows);
                }
                else if (IsSelectAll(q))
                {
                    answer = chosen.Count > 0 ? string.Join(", ", chosen) : "-1";
                }
                else
                {
                    answer = chosen.Count > 0 ? chosen[0].ToString() : "-1";
                }
                result[i] = new SurveyQuestionAnswer { questionId = q.questionId, answer = answer };
            }
            return result;
        }

        private static void Send()
        {
            CurrentStep = Step.Sending;
            if (_runner == null)
            {
                var go = new GameObject("VeraWorldSurvey");
                if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(go);
                _runner = go.AddComponent<Runner>();
            }
            _runner.StartCoroutine(SendRoutine(_info, BuildAnswers()));
        }

        private static IEnumerator SendRoutine(VERASurveyInfo info, SurveyQuestionAnswer[] answers)
        {
            bool finished = false;
            bool ok = false;
            IEnumerator upload = null;
            Component io = null;
            try
            {
                if (SendOverride != null)
                {
                    upload = SendOverride(info, answers);
                }
                else
                {
                    // SurveyInterfaceIO is internal to VERA; VERA is kept whole
                    // in link.xml, so reflection finds it in the web build too.
                    Type ioType = typeof(VERASurveyInfo).Assembly.GetType("VERA.SurveyInterfaceIO");
                    MethodInfo output = ioType?.GetMethod("OutputSurveyResults", BindingFlags.Public | BindingFlags.Instance);
                    if (output != null)
                    {
                        io = _runner.gameObject.AddComponent(ioType);
                        upload = (IEnumerator)output.Invoke(io, new object[] { info, answers });
                    }
                    else
                    {
                        Debug.LogError("[VeraWorldSurvey] VERA's SurveyInterfaceIO.OutputSurveyResults not found; answers not sent.");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (upload != null)
            {
                _runner.StartCoroutine(Wrap(upload, () =>
                {
                    finished = true;
                    ok = SendOverride != null || ReadUploaded(io);
                }));
                float until = Time.unscaledTime + SendTimeoutSeconds;
                while (!finished && Time.unscaledTime < until) yield return null;
            }

            Uploaded = finished && ok;
            StudyEventLogger.Instance?.LogEvent("vera_survey_world_submitted", info.surveyId ?? "",
                $"uploaded={(Uploaded ? 1 : 0)};finished={(finished ? 1 : 0)};" +
                $"seconds={Time.unscaledTime - _openedAt:0.0};answers={string.Join("|", Array.ConvertAll(answers, a => a.answer))}");
            if (_info == info) CurrentStep = Step.Done;
        }

        private static bool ReadUploaded(Component io)
        {
            var prop = io != null ? io.GetType().GetProperty("uploadSuccessful") : null;
            return prop != null && prop.GetValue(io) is bool b && b;
        }

        private static IEnumerator Wrap(IEnumerator inner, Action then)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!inner.MoveNext()) break;
                    current = inner.Current;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    break;
                }
                yield return current;
            }
            then();
        }

        /// <summary>After the thank-you screen: closes the panel and hands back to the study.</summary>
        public static void Finish()
        {
            if (!IsActive || CurrentStep != Step.Done) return;
            Action done = _onDone;
            _info = null;
            _onDone = null;
            _answers = null;
            done?.Invoke();
        }

        private sealed class Runner : MonoBehaviour { }
    }
}
