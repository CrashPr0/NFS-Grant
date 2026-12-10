using System;
using UnityEngine;
#if VERAFile_Experiment_Telemetry || VERAIV_Condition
using VERA;
#endif

namespace NSFGrant.Vera
{
    /// <summary>
    /// Read-only view of the VERA plugin's session for the rest of the study
    /// code (StudyIntake, VeraPluginAdapter), so only the Vera folder touches
    /// the plugin API.
    ///
    /// Compiles against the plugin only where VERA's code generation has run:
    /// selecting an experiment in VERA > Settings writes per-item scripting
    /// defines (VERAFile_&lt;FileType&gt;, VERAIV_&lt;Variable&gt;).
    /// VERAFile_Experiment_Telemetry is auto-created for every experiment, so
    /// it doubles as "the plugin and an experiment are present".
    /// </summary>
    public static class VeraSession
    {
        [Serializable]
        private class BuildAuthentication
        {
            public bool authenticated;
            public string activeExperimentName;
        }

        private static bool? _buildConnected;
        private static string _experimentName;

#if VERAIV_Condition
        // VERA starts a session on the portal's first level and records
        // telemetry before the app can call SetCondition, so name the fixed
        // condition up front.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void SetStartingCondition()
        {
            var fixedCondition = NSFGrant.Core.StudyProtocol.FixedCondition;
            if (fixedCondition.HasValue)
            {
                VERASessionManager.StartingConditions["Condition"] = fixedCondition.Value.ToString();
            }
        }
#endif

        /// <summary>
        /// True when this build was made from an editor signed in to VERA with
        /// an active experiment (VERA writes that state into the build as the
        /// VERABuildAuthentication resource). False on unconnected builds,
        /// e.g. a student's checkout that never signed in.
        /// </summary>
        public static bool BuildConnected
        {
            get
            {
                if (_buildConnected == null)
                {
                    var json = Resources.Load<TextAsset>("VERABuildAuthentication");
                    var auth = json != null ? JsonUtility.FromJson<BuildAuthentication>(json.text) : null;
                    _buildConnected = auth != null && auth.authenticated;
                    _experimentName = auth?.activeExperimentName;
                }
                return _buildConnected.Value;
            }
        }

        /// <summary>The build's active VERA experiment, when connected.</summary>
        public static string ExperimentName => BuildConnected ? _experimentName : null;

        /// <summary>
        /// VERA has a participant session running (portal IDs received and the
        /// participant created) and can upload for it.
        /// VERASessionManager.initialized alone only means the logger is up;
        /// the participant doesn't exist yet, so reading its ID then throws.
        /// </summary>
        public static bool IsReady
        {
            get
            {
#if VERAFile_Experiment_Telemetry
                return VERASessionManager.sessionInProgress && VERASessionManager.canUpload;
#else
                return false;
#endif
            }
        }

        /// <summary>VERA is recording this participant's session.</summary>
        public static bool IsCollecting => IsReady;

        /// <summary>
        /// This browser build is running on VERA's own participant page.
        /// Unlike <see cref="IsVeraHostedWeb"/> it is true before any session
        /// exists, so startup can tell "VERA is slow" from "not on VERA".
        /// </summary>
        public static bool OnVeraPage =>
            Application.platform == RuntimePlatform.WebGLPlayer && IsVeraUrl(Application.absoluteURL);

        /// <summary>True for a vera-xr.io address (or a subdomain of it).</summary>
        public static bool IsVeraUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Host.Equals("vera-xr.io", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".vera-xr.io", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// A browser session launched from a VERA participant link. VERA's
        /// WebGL runtime only initializes when the portal hands it site and
        /// participant IDs, so "ready in a WebGL player" means VERA-hosted.
        /// </summary>
        public static bool IsVeraHostedWeb =>
            Application.platform == RuntimePlatform.WebGLPlayer && IsReady;

        /// <summary>VERA's participant ID (portal-assigned), or null.</summary>
        public static string ParticipantId
        {
            get
            {
#if VERAFile_Experiment_Telemetry
                return IsReady ? VERASessionManager.participantID : null;
#else
                return null;
#endif
            }
        }

        /// <summary>
        /// The portal's Condition level for this participant as named on the
        /// portal (e.g. "Passive"), or null. Read as the raw string rather than
        /// the generated VERAIV_Condition enum, whose members are prefixed
        /// ("V_Passive").
        /// </summary>
        public static string Condition
        {
            get
            {
#if VERAIV_Condition
                return IsReady ? VERASessionManager.GetSelectedIVValue("Condition") : null;
#else
                return null;
#endif
            }
        }

        /// <summary>
        /// Tells VERA which Condition level this session actually runs, so
        /// its "conditions" column matches (StudyProtocol.FixedCondition
        /// overrides what the portal assigned). No-op without a session.
        /// </summary>
        public static void SetCondition(string portalLevelName)
        {
#if VERAIV_Condition
            if (IsReady && !string.IsNullOrEmpty(portalLevelName))
            {
                VERASessionManager.SetSelectedIVValue("Condition", portalLevelName);
            }
#endif
        }

        /// <summary>
        /// Starts the experiment's Mid-VR questionnaire through VERA (the
        /// survey imported on the portal whose name contains "mid", fetched
        /// into Resources/GeneratedSurveyInfos by VERA > Surveys). In a
        /// headset it runs on the hall's world-space panel (VeraWorldSurvey)
        /// so the participant stays in VR; otherwise, or if it has question
        /// types that panel can't ask, in VERA's web form, which leaves VR
        /// until they submit. onDone runs after. Returns false, starting nothing,
        /// when there is no VERA session or no such survey in this build.
        /// </summary>
        public static bool TryStartMidSurvey(Action onDone)
        {
#if VERAFile_Experiment_Telemetry
            if (!IsReady)
            {
                return false;
            }
            foreach (var info in Resources.LoadAll<VERASurveyInfo>("GeneratedSurveyInfos"))
            {
                if (info != null && info.surveyName != null &&
                    info.surveyName.IndexOf("mid", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (NSFGrant.Core.StudyProtocol.VeraSurveysInWorld && NSFGrant.Core.PlatformDetector.IsXRActive &&
                        VeraWorldSurvey.CanShow(info))
                    {
                        // On the hall's own panel, without leaving VR.
                        VeraWorldSurvey.Start(info, onDone);
                    }
                    else
                    {
                        VERASessionManager.StartSurvey(info, onDone, runInWeb: true, transportToLobby: false);
                    }
                    return true;
                }
            }
#endif
            return false;
        }

        /// <summary>
        /// Ends VERA's session: stops collection, flushes to the portal and
        /// marks the participant Completed (skipping it leaves them
        /// Incomplete). In a browser it also closes the WebXR session, so call
        /// it last. No-op when VERA isn't recording.
        /// </summary>
        public static void FinalizeSession()
        {
#if VERAFile_Experiment_Telemetry
            if (IsCollecting)
            {
                VERASessionManager.FinalizeSession();
            }
#endif
        }
    }
}
