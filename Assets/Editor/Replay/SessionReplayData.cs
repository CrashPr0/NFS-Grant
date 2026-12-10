using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace NSFGrant.EditorTools.Replay
{
    /// <summary>
    /// One participant session read back from VERA's data files: the head
    /// path (and controllers when the headset was tracked) plus the study
    /// event timeline, all on VERA's "ts" clock (seconds since the VERA
    /// session began), so poses and events line up.
    ///
    /// Sources, by preference:
    ///  - Experiment_Telemetry.csv: VERA's own per-frame headset/controller
    ///    log (headset sessions only; desktop rows are "not detected").
    ///  - Gaze_Samples.csv: the app's head pose copy (headset sessions; under
    ///    IRB 26-285 desktop movement is not collected).
    ///  - StudyEvents.csv: rooms, exhibits, surveys; used for captions.
    /// </summary>
    public sealed class SessionReplayData
    {
        public struct Pose
        {
            public float T;
            public Vector3 HeadPos;
            public Quaternion HeadRot;
            public bool HasLeft, HasRight;
            public Vector3 LeftPos, RightPos;
            public Quaternion LeftRot, RightRot;
        }

        public struct StudyEvent
        {
            public float T;
            public string Type, Target, Detail;
        }

        public string ParticipantId = "";
        public string Condition = "";
        public string PoseSource = "";
        public readonly List<Pose> Poses = new List<Pose>();
        public readonly List<StudyEvent> Events = new List<StudyEvent>();

        public float StartTime => Poses.Count > 0 ? Poses[0].T : 0f;
        public float EndTime => Poses.Count > 0 ? Poses[Poses.Count - 1].T : 0f;
        public float Duration => EndTime - StartTime;

        /// <summary>Participant ID used for the room-layout counterbalance.</summary>
        public string LayoutId
        {
            get
            {
                foreach (var e in Events)
                {
                    if (e.Type == "counterbalance_assignment" && !string.IsNullOrEmpty(e.Target))
                    {
                        return e.Target;
                    }
                }
                return ParticipantId;
            }
        }

        // ---------------------------------------------------------------- load

        /// <summary>
        /// Finds every session under <paramref name="root"/> (any folder
        /// layout: a VERA download, Assets/VERA/data, loose files). Files are
        /// grouped by folder and then by the pID column inside them, so a
        /// combined CSV holding many participants also works. "-partial"
        /// copies are skipped when the full file is present.
        /// </summary>
        public static List<SessionReplayData> LoadAll(string root, List<string> log)
        {
            var groups = new Dictionary<string, Dictionary<string, List<string>>>();
            foreach (string path in Directory.GetFiles(root, "*.csv", SearchOption.AllDirectories))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                string kind = KindOf(name);
                if (kind == null)
                {
                    continue;
                }
                if (name.EndsWith("-partial", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(Path.GetDirectoryName(path), name.Substring(0, name.Length - 8) + ".csv")))
                {
                    continue;
                }
                string dir = Path.GetDirectoryName(path);
                if (!groups.TryGetValue(dir, out var kinds))
                {
                    groups[dir] = kinds = new Dictionary<string, List<string>>();
                }
                if (!kinds.TryGetValue(kind, out var list))
                {
                    kinds[kind] = list = new List<string>();
                }
                list.Add(path);
            }

            var sessions = new List<SessionReplayData>();
            foreach (var dir in groups.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                // Rows by participant, per file kind, across this folder.
                var byPid = new Dictionary<string, SessionReplayData>();
                var kinds = groups[dir];
                foreach (string kind in new[] { "telemetry", "gaze", "events" })
                {
                    if (!kinds.TryGetValue(kind, out var files))
                    {
                        continue;
                    }
                    foreach (string file in files)
                    {
                        ReadFile(file, kind, byPid, log);
                    }
                }
                foreach (var s in byPid.Values)
                {
                    s.Finish();
                    if (s.Poses.Count < 2)
                    {
                        log?.Add($"skip {s.ParticipantId} ({Rel(root, dir)}): no head positions " +
                                 "(desktop sessions don't record movement)");
                        continue;
                    }
                    sessions.Add(s);
                }
            }
            return sessions;
        }

        private static string KindOf(string fileName)
        {
            if (fileName.IndexOf("Experiment_Telemetry", StringComparison.OrdinalIgnoreCase) >= 0) return "telemetry";
            if (fileName.IndexOf("Gaze_Samples", StringComparison.OrdinalIgnoreCase) >= 0) return "gaze";
            if (fileName.IndexOf("StudyEvents", StringComparison.OrdinalIgnoreCase) >= 0) return "events";
            return null;
        }

        private static string Rel(string root, string path)
        {
            string r = Path.GetFullPath(root).TrimEnd('/', '\\');
            string p = Path.GetFullPath(path);
            return p.StartsWith(r) ? p.Substring(r.Length).TrimStart('/', '\\') : p;
        }

        // Telemetry and gaze rows land in separate lists first; Finish picks one.
        private readonly List<Pose> _telemetry = new List<Pose>();
        private readonly List<Pose> _gaze = new List<Pose>();

        private static void ReadFile(string file, string kind,
            Dictionary<string, SessionReplayData> byPid, List<string> log)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (Exception e)
            {
                log?.Add($"cannot read {file}: {e.Message}");
                return;
            }
            if (lines.Length < 2)
            {
                return;
            }
            var header = ParseCsvLine(lines[0]);
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < header.Count; i++)
            {
                col[header[i].Trim()] = i;
            }
            if (!col.ContainsKey("pID") || !col.ContainsKey("ts"))
            {
                log?.Add($"skip {file}: no pID/ts columns");
                return;
            }

            for (int li = 1; li < lines.Length; li++)
            {
                if (string.IsNullOrWhiteSpace(lines[li]))
                {
                    continue;
                }
                var f = ParseCsvLine(lines[li]);
                string pid = Get(f, col, "pID");
                if (string.IsNullOrEmpty(pid) || !TryFloat(Get(f, col, "ts"), out float t))
                {
                    continue;
                }
                if (!byPid.TryGetValue(pid, out var s))
                {
                    byPid[pid] = s = new SessionReplayData { ParticipantId = pid };
                }
                if (string.IsNullOrEmpty(s.Condition))
                {
                    s.Condition = Get(f, col, "conditions");
                }

                switch (kind)
                {
                    case "telemetry":
                        if (Get(f, col, "headsetDetected") != "true")
                        {
                            break;
                        }
                        var p = new Pose
                        {
                            T = t,
                            HeadPos = Vec(f, col, "headsetVirtualPos"),
                            HeadRot = Quat(f, col, "headsetVirtualRotQuat"),
                            HasLeft = Get(f, col, "leftDetected") == "true",
                            HasRight = Get(f, col, "rightDetected") == "true",
                        };
                        if (p.HasLeft)
                        {
                            p.LeftPos = Vec(f, col, "leftControllerVirtualPos");
                            p.LeftRot = Quat(f, col, "leftControllerVirtualRotQuat");
                        }
                        if (p.HasRight)
                        {
                            p.RightPos = Vec(f, col, "rightControllerVirtualPos");
                            p.RightRot = Quat(f, col, "rightControllerVirtualRotQuat");
                        }
                        if (IsFinite(p.HeadPos))
                        {
                            s._telemetry.Add(p);
                        }
                        break;

                    case "gaze":
                        var g = new Pose
                        {
                            T = t,
                            HeadPos = new Vector3(F(f, col, "head_pos_x"), F(f, col, "head_pos_y"), F(f, col, "head_pos_z")),
                            HeadRot = new Quaternion(F(f, col, "head_rot_x"), F(f, col, "head_rot_y"),
                                F(f, col, "head_rot_z"), F(f, col, "head_rot_w")),
                        };
                        if (IsFinite(g.HeadPos))
                        {
                            s._gaze.Add(g);
                        }
                        break;

                    case "events":
                        s.Events.Add(new StudyEvent
                        {
                            T = t,
                            Type = Get(f, col, "event_type"),
                            Target = Get(f, col, "target_id"),
                            Detail = Get(f, col, "detail"),
                        });
                        break;
                }
            }
        }

        private void Finish()
        {
            List<Pose> chosen;
            if (_telemetry.Count >= 2)
            {
                chosen = _telemetry;
                PoseSource = "Experiment_Telemetry";
            }
            else
            {
                chosen = _gaze;
                PoseSource = "Gaze_Samples";
            }
            chosen.Sort((a, b) => a.T.CompareTo(b.T));
            for (int i = 0; i < chosen.Count; i++)
            {
                var p = chosen[i];
                p.HeadRot = Normalize(p.HeadRot);
                chosen[i] = p;
            }
            Poses.AddRange(chosen);
            Events.Sort((a, b) => a.T.CompareTo(b.T));
            Condition = (Condition ?? "").Replace("Condition: ", "");
        }

        // -------------------------------------------------------------- sample

        /// <summary>Interpolated pose at VERA time <paramref name="t"/>.</summary>
        public Pose Sample(float t)
        {
            if (t <= Poses[0].T) return Poses[0];
            if (t >= Poses[Poses.Count - 1].T) return Poses[Poses.Count - 1];
            int lo = 0, hi = Poses.Count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Poses[mid].T <= t) lo = mid; else hi = mid;
            }
            Pose a = Poses[lo], b = Poses[hi];
            float span = b.T - a.T;
            // A gap (pause, untracked stretch) holds the last pose instead of
            // gliding across the room.
            if (span > 2f)
            {
                return a;
            }
            float k = span > 1e-4f ? (t - a.T) / span : 0f;
            return new Pose
            {
                T = t,
                HeadPos = Vector3.Lerp(a.HeadPos, b.HeadPos, k),
                HeadRot = Quaternion.Slerp(a.HeadRot, b.HeadRot, k),
                HasLeft = a.HasLeft && b.HasLeft,
                HasRight = a.HasRight && b.HasRight,
                LeftPos = Vector3.Lerp(a.LeftPos, b.LeftPos, k),
                RightPos = Vector3.Lerp(a.RightPos, b.RightPos, k),
                LeftRot = Quaternion.Slerp(Normalize(a.LeftRot), Normalize(b.LeftRot), k),
                RightRot = Quaternion.Slerp(Normalize(a.RightRot), Normalize(b.RightRot), k),
            };
        }

        /// <summary>Room the participant was in at time t, from station_enter/exit.</summary>
        public string RoomAt(float t)
        {
            string room = "";
            foreach (var e in Events)
            {
                if (e.T > t) break;
                if (e.Type == "station_enter") room = e.Target;
                else if (e.Type == "station_exit" && e.Target == room) room = "";
            }
            return room;
        }

        /// <summary>Readable caption for an event, or null to leave it out.</summary>
        public static string Caption(StudyEvent e)
        {
            string target = Pretty(e.Target);
            switch (e.Type)
            {
                case "exploration_start": return "Starts exploring";
                case "station_enter": return "Enters " + target;
                case "station_exit": return "Leaves " + target;
                case "zone_explored": return "Explored " + target;
                case "object_activated": return "Opens " + target;
                case "panel_detail": return "Reads " + target;
                case "content_link_open": return "Opens link from " + target;
                case "content_browser_open": return "Opens web page";
                case "pdf_open": return "Opens document " + target;
                case "docent_suggest": return "Docent suggests " + target;
                case "mid_survey_trigger": return "Mid-study questions start";
                case "mid_survey_returned": return "Mid-study questions done";
                case "quiz_start": return "Questions: " + target;
                case "quiz_complete": return "Questions finished";
                case "exploration_end_requested": return "Chooses to finish";
                case "exploration_complete": return "Finishes exploring";
                case "post_survey_opened": return "Final questionnaire opens";
                case "session_end": return "Session ends";
                default: return null;
            }
        }

        public static string Pretty(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string s = id.Replace("_", " ");
            // SDG04 QualityEducation -> SDG 4 Quality Education
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString().Replace("SDG0", "SDG ").Replace("SDG1", "SDG 1");
        }

        // ------------------------------------------------------------- helpers

        private static string Get(List<string> f, Dictionary<string, int> col, string name)
        {
            return col.TryGetValue(name, out int i) && i < f.Count ? f[i] : "";
        }

        private static float F(List<string> f, Dictionary<string, int> col, string name)
        {
            return TryFloat(Get(f, col, name), out float v) ? v : float.NaN;
        }

        private static Vector3 Vec(List<string> f, Dictionary<string, int> col, string prefix)
        {
            return new Vector3(F(f, col, prefix + "X"), F(f, col, prefix + "Y"), F(f, col, prefix + "Z"));
        }

        private static Quaternion Quat(List<string> f, Dictionary<string, int> col, string prefix)
        {
            return new Quaternion(F(f, col, prefix + "X"), F(f, col, prefix + "Y"),
                F(f, col, prefix + "Z"), F(f, col, prefix + "W"));
        }

        private static bool TryFloat(string s, out float v)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        private static bool IsFinite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                     float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
        }

        private static Quaternion Normalize(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (float.IsNaN(m) || m < 1e-6f) return Quaternion.identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }

        private static List<string> ParseCsvLine(string line)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else quoted = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
                else if (c != '\r') sb.Append(c);
            }
            result.Add(sb.ToString());
            return result;
        }
    }
}
