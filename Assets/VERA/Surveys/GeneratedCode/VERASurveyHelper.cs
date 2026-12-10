// Copyright (c) 2024-2026 University of Central Florida for VERA. All rights reserved. <https://vera-xr.io>
// SPDX-FileCopyrightText: 2024-2026 University of Central Florida for VERA <https://vera-xr.io>
// SPDX-License-Identifier: LicenseRef-VERA

using UnityEngine;
using System;
using System.Collections.Generic;

namespace VERA
{
	/// <summary>
	/// Static helper class for starting surveys and reading survey responses in your VERA experiment.
	/// <br/><br/>This class has been automatically generated based on your surveys defined in the VERA portal for your currently selected experiment.
	/// Use StartSurvey() to begin a survey for the current participant.
	/// Pass an Action&lt;VERASurveyResults&gt; completion callback to receive that submission's responses, or an Action to keep an existing callback.
	/// Subscribe to onSurveySubmitted to receive the responses as soon as the participant submits a survey.
	/// Use GetSurveyResponses() to fetch that participant's completed responses from the VERA server.
	/// </summary>
	public static class VERASurveyHelper
	{

		/// <summary>
		/// Enum of available surveys in this experiment.
		/// <br/><br/>This enum has been generated based on your surveys defined in the VERA portal for your currently selected experiment.
		/// Each enum value is prefixed with S_ to avoid issues with names starting with numbers or other invalid enum names.
		/// </summary>
		public enum VERASurveyReference
		{
			/// <summary>Mid-Study Questionnaire</summary>
			S_MidStudyQuestionnaire,
			/// <summary>Post-Study Questionnaire</summary>
			S_PostStudyQuestionnaire,
			/// <summary>Pre-Study Questionnaire</summary>
			S_PreStudyQuestionnaire,
		}

		/// <summary>
		/// Mapping of survey IDs to VERASurveyReference enum values for easy lookup when only the survey ID is known (e.g. in trials)
		/// </summary>
		private static Dictionary<string, VERASurveyReference> surveyIdToReferenceMap = new Dictionary<string, VERASurveyReference>
		{
			{ "6b1ad43a7456bbb7c91a9dc7", VERASurveyReference.S_MidStudyQuestionnaire },
			{ "6b1ad47d7456bbb7c91a9e7a", VERASurveyReference.S_PostStudyQuestionnaire },
			{ "6b1ad4167456bbb7c91a9d11", VERASurveyReference.S_PreStudyQuestionnaire },
		};

		/// <summary>
		/// Gets the VERASurveyReference enum value corresponding to the given survey ID.
		/// <br/><br/>This method can be useful when utilizing trials or other features which reference surveys by their ID.
		/// </summary>
		/// <param name="surveyId">The ID of the survey.</param>
		/// <returns>The corresponding VERASurveyReference enum value, or null if not found.</returns>
		public static VERASurveyReference? GetSurveyReferenceById(string surveyId)
		{
			if (surveyIdToReferenceMap.TryGetValue(surveyId, out var reference))
			{
				return reference;
			}

			Debug.LogWarning($"[VERASurveyHelper] No survey reference found for survey ID: {surveyId}");
			return null;
		}

		/// <summary>
		/// Invoked when the participant submits a survey in the VERA survey interface.
		/// <br/><br/>The argument is that submission's responses, returned live from the answers just collected.
		/// Each entry in <see cref="VERASurveyResults.results"/> is one answered question (question text, answer, and optional other text).
		/// sessionNumber is the current visit when one is assigned. instanceNumber is the 1-based run of this survey during the current play session.
		/// </summary>
		public static event Action<VERASurveyResults> onSurveySubmitted
		{
			add { VERASessionManager.onSurveySubmitted += value; }
			remove { VERASessionManager.onSurveySubmitted -= value; }
		}

		/// <summary>
		/// Starts the specified survey for the current participant.
		/// </summary>
		/// <param name="surveyToStart">The survey to start, specified using the VERASurveyReference enum</param>
		/// <param name="onSurveyComplete">Invoked when the survey is completed by the participant.</param>
		/// <param name="runInWeb">Whether the survey should be run in the web context (i.e. not in VR). Default is false.</param>
		/// <param name="transportToLobby">Whether to temporarily transport the participant to a survey lobby while the survey is active. Default is true.</param>
		/// <param name="heightOffset">How far the survey will be offset vertically from the user's head position. Default is 0.</param>
		/// <param name="distanceOffset">How far the survey will be offset horizontally from the user's head position. Default is 3.</param>
		public static void StartSurvey(VERASurveyReference surveyToStart, Action onSurveyComplete, bool runInWeb = false, bool transportToLobby = true, float heightOffset = 0f, float distanceOffset = 3f)
		{
			Action<VERASurveyResults> callback = onSurveyComplete == null ? null : _ => onSurveyComplete();
			StartSurvey(surveyToStart, callback, runInWeb, transportToLobby, heightOffset, distanceOffset);
		}

		/// <summary>
		/// Starts the specified survey for the current participant.
		/// <br/><br/>onSurveyComplete receives the responses from the submission that just finished.
		/// </summary>
		/// <param name="surveyToStart">The survey to start, specified using the VERASurveyReference enum</param>
		/// <param name="onSurveyComplete">Invoked when the survey is completed. The argument is that submission's responses.</param>
		/// <param name="runInWeb">Whether the survey should be run in the web context (i.e. not in VR). Default is false.</param>
		/// <param name="transportToLobby">Whether to temporarily transport the participant to a survey lobby while the survey is active. Default is true.</param>
		/// <param name="heightOffset">How far the survey will be offset vertically from the user's head position. Default is 0.</param>
		/// <param name="distanceOffset">How far the survey will be offset horizontally from the user's head position. Default is 3.</param>
		public static void StartSurvey(VERASurveyReference surveyToStart, Action<VERASurveyResults> onSurveyComplete, bool runInWeb = false, bool transportToLobby = true, float heightOffset = 0f, float distanceOffset = 3f)
		{
			// Get the resource path for the selected survey
			string resourcePath = surveyToStart switch
			{
				VERASurveyReference.S_MidStudyQuestionnaire => "GeneratedSurveyInfos/Mid-Study Questionnaire",
				VERASurveyReference.S_PostStudyQuestionnaire => "GeneratedSurveyInfos/Post-Study Questionnaire",
				VERASurveyReference.S_PreStudyQuestionnaire => "GeneratedSurveyInfos/Pre-Study Questionnaire",
				_ => throw new ArgumentException($"Unknown survey reference: {surveyToStart}")
			};

			// Load the survey info from Resources
			VERASurveyInfo surveyInfo = Resources.Load<VERASurveyInfo>(resourcePath);

			if (surveyInfo == null)
			{
				Debug.LogError($"[VERASurveyHelper] Failed to load survey info at path: {resourcePath}");
				return;
			}

			// Start the survey using VERASessionManager
			VERASessionManager.StartSurvey(surveyInfo, onSurveyComplete, runInWeb, transportToLobby, heightOffset, distanceOffset);
		}

		/// <summary>
		/// Starts the specified survey for the current participant in the web context.
		/// <br/><br/>This is a convenience overload equivalent to calling StartSurvey with runInWeb = true.
		/// </summary>
		/// <param name="surveyToStart">The survey to start, specified using the VERASurveyReference enum</param>
		/// <param name="onSurveyComplete">Invoked when the survey is completed by the participant.</param>
		public static void StartSurveyInWeb(VERASurveyReference surveyToStart, Action onSurveyComplete)
		{
			StartSurvey(surveyToStart, onSurveyComplete: onSurveyComplete, runInWeb: true);
		}

		/// <summary>
		/// Starts the specified survey for the current participant in the web context.
		/// <br/><br/>This is a convenience overload equivalent to calling StartSurvey with runInWeb = true.
		/// <br/><br/>onSurveyComplete receives the responses from the submission that just finished.
		/// </summary>
		/// <param name="surveyToStart">The survey to start, specified using the VERASurveyReference enum</param>
		/// <param name="onSurveyComplete">Invoked when the survey is completed. The argument is that submission's responses.</param>
		public static void StartSurveyInWeb(VERASurveyReference surveyToStart, Action<VERASurveyResults> onSurveyComplete)
		{
			StartSurvey(surveyToStart, onSurveyComplete: onSurveyComplete, runInWeb: true);
		}

		/// <summary>
		/// Fetches the current participant's completed responses for the specified survey from the VERA server.
		/// <br/><br/>Leave sessionNumber and instanceNumber unset to return every completion of this survey.
		/// <br/><br/>Rows are ordered by run, then by question number.
		/// A participant who has not completed the survey invokes onFailure.
		/// </summary>
		/// <param name="survey">The survey to fetch responses for.</param>
		/// <param name="onSuccess">Called with the response set when the request succeeds.</param>
		/// <param name="sessionNumber">Optional longitudinal visit number (1, 2, 3, ...). Filters responses to only the specified session.</param>
		/// <param name="instanceNumber">Optional run number (1, 2, 3, ...). Filters responses to only the specified run of the survey (i.e., the first time the participant took the survey, the second time they took it, etc.). If sessionNumber is also set, this filters responses to only the specified run of the survey within that session (for example, the second run of the survey within the second session visit).</param>
		/// <param name="onFailure">Called with an error message when the request fails.</param>
		public static void GetSurveyResponses(VERASurveyReference survey, Action<VERASurveyResults> onSuccess, int? sessionNumber = null, int? instanceNumber = null, Action<string> onFailure = null)
		{
			if (!TryGetSurveyId(survey, out string surveyId))
			{
				string message = $"[VERASurveyHelper] No survey ID found for survey reference: {survey}";
				Debug.LogWarning(message);
				onFailure?.Invoke(message);
				return;
			}

			VERASessionManager.GetSurveyResponses(surveyId, onSuccess, sessionNumber, instanceNumber, onFailure);
		}

		private static bool TryGetSurveyId(VERASurveyReference survey, out string surveyId)
		{
			surveyId = survey switch
			{
				VERASurveyReference.S_MidStudyQuestionnaire => "6b1ad43a7456bbb7c91a9dc7",
				VERASurveyReference.S_PostStudyQuestionnaire => "6b1ad47d7456bbb7c91a9e7a",
				VERASurveyReference.S_PreStudyQuestionnaire => "6b1ad4167456bbb7c91a9d11",
				_ => null
			};

			return !string.IsNullOrEmpty(surveyId);
		}
	}
}
