using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using NSFGrant.Core;
using NSFGrant.Stations;
using Debug = UnityEngine.Debug;

namespace NSFGrant.EditorTools.Replay
{
    /// <summary>
    /// Batch-imports participant sessions downloaded from VERA and renders a
    /// digest for each one:
    ///  - &lt;pid&gt;_replay.mp4: first-person replay through the participant's
    ///    eyes, in their counterbalanced room layout, with a caption bar
    ///    (time, room, latest action) and a soft subtitle track of events.
    ///  - &lt;pid&gt;_path.png: top-down map of the walking path.
    ///  - sessions_digest.csv: one row per session (duration, path length,
    ///    rooms visited, time in each room, exhibits opened).
    ///
    /// Batch (graphics on, so no -nographics):
    ///   ./scripts/unity-tasks.sh replay-videos &lt;VERA data folder&gt; [out folder]
    /// or Unity -batchmode -quit -executeMethod
    ///   NSFGrant.EditorTools.Replay.SessionReplayVideos.RenderAll
    ///   -replayIn DIR [-replayOut DIR] [-replayFps 15] [-replaySpeed 1]
    ///   [-replaySize 1280x720] [-replayMaxSeconds N] [-replayOnly P23]
    ///   [-replayFfmpeg PATH]
    /// Menu: NSF Grant > Analysis > Render Session Replays...
    ///
    /// Needs head positions, which VERA records for headset sessions only
    /// (desktop sessions are skipped and listed in the digest).
    /// </summary>
    public static class SessionReplayVideos
    {
        private const string ScenePath = "Assets/Scenes/DiscoveryHall.unity";
        private const string Tag = "[SessionReplay] ";

        public sealed class Options
        {
            public string InputDir;
            public string OutputDir;
            public int Fps = 15;
            public float Speed = 1f;
            public int Width = 1280, Height = 720;
            public float MaxSeconds = 0f;
            public string Only;
            public string Ffmpeg;
            public float FieldOfView = 80f;
        }

        [MenuItem("NSF Grant/Analysis/Render Session Replays...")]
        public static void RenderFromMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }
            string input = EditorUtility.OpenFolderPanel("Folder of VERA session data", "", "");
            if (string.IsNullOrEmpty(input))
            {
                return;
            }
            var options = new Options { InputDir = input, OutputDir = Path.Combine(input, "replays") };
            int made = Run(options, out string summary);
            EditorUtility.DisplayDialog("Session replays", summary, "OK");
            if (made > 0)
            {
                EditorUtility.RevealInFinder(options.OutputDir);
            }
        }

        /// <summary>Batch entry point. Exits 0 when at least one video was written.</summary>
        public static void RenderAll()
        {
            int code;
            try
            {
                var options = ParseArgs(Environment.GetCommandLineArgs());
                int made = Run(options, out string summary);
                Debug.Log(Tag + summary);
                code = made > 0 ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogError(Tag + e);
                code = 2;
            }
            EditorApplication.Exit(code);
        }

        private static Options ParseArgs(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length - 1; i++)
            {
                string v = args[i + 1];
                switch (args[i])
                {
                    case "-replayIn": o.InputDir = v; break;
                    case "-replayOut": o.OutputDir = v; break;
                    case "-replayFps": o.Fps = int.Parse(v, CultureInfo.InvariantCulture); break;
                    case "-replaySpeed": o.Speed = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "-replayMaxSeconds": o.MaxSeconds = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "-replayOnly": o.Only = v; break;
                    case "-replayFfmpeg": o.Ffmpeg = v; break;
                    case "-replaySize":
                        var wh = v.ToLowerInvariant().Split('x');
                        o.Width = int.Parse(wh[0], CultureInfo.InvariantCulture);
                        o.Height = int.Parse(wh[1], CultureInfo.InvariantCulture);
                        break;
                }
            }
            if (string.IsNullOrEmpty(o.InputDir))
            {
                throw new ArgumentException("Pass -replayIn <folder of VERA session data>.");
            }
            if (string.IsNullOrEmpty(o.OutputDir))
            {
                o.OutputDir = Path.Combine(o.InputDir, "replays");
            }
            return o;
        }

        // ----------------------------------------------------------------- run

        public static int Run(Options o, out string summary)
        {
            if (!Directory.Exists(o.InputDir))
            {
                summary = "Input folder not found: " + o.InputDir;
                return 0;
            }
            o.Fps = Mathf.Clamp(o.Fps, 1, 60);
            o.Speed = Mathf.Max(0.1f, o.Speed);
            o.Width &= ~1; o.Height &= ~1; // x264 needs even sizes
            string ffmpeg = FindFfmpeg(o.Ffmpeg);
            if (ffmpeg == null)
            {
                summary = "ffmpeg not found. Install it (brew install ffmpeg) or pass -replayFfmpeg.";
                return 0;
            }
            Directory.CreateDirectory(o.OutputDir);

            var log = new List<string>();
            var sessions = SessionReplayData.LoadAll(o.InputDir, log);
            if (!string.IsNullOrEmpty(o.Only))
            {
                sessions = sessions.Where(s => s.ParticipantId == o.Only).ToList();
            }
            foreach (var line in log)
            {
                Debug.Log(Tag + line);
            }
            if (sessions.Count == 0)
            {
                WriteDigest(o.OutputDir, new List<DigestRow>(), log);
                summary = "No sessions with head positions under " + o.InputDir +
                          (log.Count > 0 ? "\n" + string.Join("\n", log) : "");
                return 0;
            }

            var previous = EditorSceneManager.GetSceneManagerSetup();
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var rows = new List<DigestRow>();
            int made = 0;
            try
            {
                var counterbalance = UnityEngine.Object.FindFirstObjectByType<CounterbalanceManager>();
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    string label = $"{s.ParticipantId} ({i + 1}/{sessions.Count})";
                    if (counterbalance != null)
                    {
                        counterbalance.Apply(s.LayoutId);
                    }
                    var row = Digest(s);
                    try
                    {
                        row.Video = RenderVideo(s, o, ffmpeg, label);
                        row.PathMap = RenderPathMap(s, o);
                        made++;
                    }
                    catch (Exception e)
                    {
                        row.Note = e.Message;
                        Debug.LogError(Tag + label + ": " + e);
                    }
                    rows.Add(row);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                // The counterbalance moved stations; reopen so nothing is saved.
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                if (previous != null && previous.Length > 0 && !Application.isBatchMode)
                {
                    EditorSceneManager.RestoreSceneManagerSetup(previous);
                }
            }

            WriteDigest(o.OutputDir, rows, log);
            summary = $"{made} of {sessions.Count} session replays written to {o.OutputDir}" +
                      (log.Count > 0 ? $" ({log.Count} skipped or unreadable; see sessions_digest.csv)" : "");
            return made;
        }

        // --------------------------------------------------------------- video

        private static string RenderVideo(SessionReplayData s, Options o, string ffmpeg, string label)
        {
            string baseName = Safe(s.ParticipantId) + "_replay";
            string mp4 = Path.Combine(o.OutputDir, baseName + ".mp4");
            string srt = Path.Combine(o.OutputDir, baseName + ".srt");
            float span = s.Duration;
            if (o.MaxSeconds > 0f) span = Mathf.Min(span, o.MaxSeconds);
            int frames = Mathf.Max(1, Mathf.CeilToInt(span / o.Speed * o.Fps));

            File.WriteAllText(srt, BuildSrt(s, o, span), new UTF8Encoding(false));

            var objects = new List<UnityEngine.Object>();
            RenderTexture rt = null;
            Texture2D tex = null;
            Process proc = null;
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                var cam = NewCamera(objects);
                cam.fieldOfView = o.FieldOfView;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 200f;

                var left = Marker(objects, new Color(0.2f, 0.6f, 1f));
                var right = Marker(objects, new Color(1f, 0.45f, 0.2f));

                var overlay = Overlay(objects, cam, o, out Text top, out Text bottom);

                rt = new RenderTexture(o.Width, o.Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    antiAliasing = 2
                };
                rt.Create();
                cam.targetTexture = rt;
                cam.aspect = (float)o.Width / o.Height;
                tex = new Texture2D(o.Width, o.Height, TextureFormat.RGB24, false);

                string args =
                    $"-hide_banner -loglevel error -y -f rawvideo -pix_fmt rgb24 -s {o.Width}x{o.Height} " +
                    $"-r {o.Fps} -i - -i \"{srt}\" -map 0:v -map 1:s -vf vflip " +
                    "-c:v libx264 -preset veryfast -crf 24 -pix_fmt yuv420p " +
                    $"-c:s mov_text -metadata:s:s:0 language=eng -movflags +faststart \"{mp4}\"";
                proc = Process.Start(new ProcessStartInfo(ffmpeg, args)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                });
                var stdin = proc.StandardInput.BaseStream;
                var errors = new StringBuilder();
                proc.ErrorDataReceived += (_, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                proc.BeginErrorReadLine();

                for (int f = 0; f < frames; f++)
                {
                    float t = s.StartTime + f * o.Speed / o.Fps;
                    var pose = s.Sample(t);
                    cam.transform.SetPositionAndRotation(pose.HeadPos, pose.HeadRot);
                    Place(left, pose.HasLeft, pose.LeftPos, pose.LeftRot);
                    Place(right, pose.HasRight, pose.RightPos, pose.RightRot);

                    string room = SessionReplayData.Pretty(s.RoomAt(t));
                    top.text = $"{s.ParticipantId}  {Clock(t - s.StartTime)} / {Clock(s.Duration)}" +
                               (string.IsNullOrEmpty(room) ? "" : "   " + room) +
                               (o.Speed != 1f ? $"   {o.Speed:0.#}x" : "");
                    bottom.text = LatestCaption(s, t, 4f);
                    Canvas.ForceUpdateCanvases();

                    cam.Render();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, o.Width, o.Height), 0, 0, false);
                    var bytes = tex.GetRawTextureData<byte>();
                    stdin.Write(bytes.ToArray(), 0, bytes.Length);

                    if (f % 30 == 0)
                    {
                        float p = (float)f / frames;
                        if (Application.isBatchMode)
                        {
                            if (f % (o.Fps * 60) == 0) Debug.Log($"{Tag}{label}: {p:P0}");
                        }
                        else if (EditorUtility.DisplayCancelableProgressBar("Session replays", $"{label}: {p:P0}", p))
                        {
                            throw new OperationCanceledException("Cancelled");
                        }
                    }
                }
                stdin.Flush();
                stdin.Close();
                proc.WaitForExit();
                if (proc.ExitCode != 0 || !File.Exists(mp4))
                {
                    throw new Exception("ffmpeg failed: " + errors);
                }
                Debug.Log($"{Tag}{label}: {mp4} ({frames} frames, {s.PoseSource})");
                return Path.GetFileName(mp4);
            }
            finally
            {
                if (proc != null && !proc.HasExited)
                {
                    try { proc.Kill(); } catch { /* already gone */ }
                }
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                foreach (var obj in objects)
                {
                    if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
                }
            }
        }

        private static string LatestCaption(SessionReplayData s, float t, float hold)
        {
            string text = "";
            float lastT = float.NegativeInfinity;
            foreach (var e in s.Events)
            {
                if (e.T > t) break;
                if (t - e.T > hold) continue;
                string c = SessionReplayData.Caption(e);
                if (c == null) continue;
                // Same moment as the caption already shown: show both.
                text = text.Length > 0 && e.T - lastT < 0.5f && !text.Contains(c) ? text + " · " + c : c;
                lastT = e.T;
            }
            return text;
        }

        private static string BuildSrt(SessionReplayData s, Options o, float span)
        {
            var sb = new StringBuilder();
            int n = 0;
            var raw = s.Events
                .Where(e => e.T >= s.StartTime && e.T <= s.StartTime + span)
                .Select(e => (e.T, Text: SessionReplayData.Caption(e)))
                .Where(c => c.Text != null)
                .ToList();
            // Events within half a second of each other share one caption.
            var captions = new List<(float T, string Text)>();
            foreach (var c in raw)
            {
                if (captions.Count > 0 && c.T - captions[captions.Count - 1].T < 0.5f)
                {
                    var prev = captions[captions.Count - 1];
                    if (!prev.Text.Contains(c.Text))
                    {
                        captions[captions.Count - 1] = (prev.T, prev.Text + " · " + c.Text);
                    }
                }
                else
                {
                    captions.Add(c);
                }
            }
            for (int i = 0; i < captions.Count; i++)
            {
                float start = (captions[i].T - s.StartTime) / o.Speed;
                float end = start + 3f;
                if (i + 1 < captions.Count)
                {
                    end = Mathf.Min(end, (captions[i + 1].T - s.StartTime) / o.Speed);
                }
                if (end <= start) end = start + 0.5f;
                sb.AppendLine((++n).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine(SrtTime(start) + " --> " + SrtTime(end));
                sb.AppendLine(captions[i].Text);
                sb.AppendLine();
            }
            if (n == 0)
            {
                sb.AppendLine("1");
                sb.AppendLine("00:00:00,000 --> 00:00:02,000");
                sb.AppendLine(s.ParticipantId);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ path map

        private static string RenderPathMap(SessionReplayData s, Options o)
        {
            string png = Path.Combine(o.OutputDir, Safe(s.ParticipantId) + "_path.png");
            var objects = new List<UnityEngine.Object>();
            RenderTexture rt = null;
            Texture2D tex = null;
            RenderTexture prevActive = RenderTexture.active;
            const int size = 1400;
            try
            {
                // Frame the rooms and the path.
                var b = new Bounds(s.Poses[0].HeadPos, Vector3.one);
                foreach (var p in s.Poses) b.Encapsulate(p.HeadPos);
                foreach (var st in UnityEngine.Object.FindObjectsByType<SdgStation>(FindObjectsSortMode.None))
                {
                    b.Encapsulate(st.transform.position);
                }
                float headY = s.Poses.Average(p => p.HeadPos.y);

                var cam = NewCamera(objects);
                cam.orthographic = true;
                cam.orthographicSize = Mathf.Max(b.extents.x, b.extents.z) + 3f;
                // Just under a typical ceiling, looking down: ceilings are
                // behind the camera, floors and walls show.
                cam.transform.SetPositionAndRotation(new Vector3(b.center.x, headY + 0.9f, b.center.z),
                    Quaternion.Euler(90f, 0f, 0f));
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 50f;

                // Vertex colours need a shader that reads them.
                var mat = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit"));
                objects.Add(mat);
                float y = headY + 0.2f;
                Color startColor = new Color(0.1f, 0.85f, 0.3f), endColor = new Color(0.95f, 0.15f, 0.15f);

                // Walked stretches as lines, green (start) to red (end); a
                // teleport or tracking gap starts a new line instead of
                // drawing through walls.
                var segment = new List<(Vector3 p, float k)>();
                void Flush()
                {
                    if (segment.Count >= 2)
                    {
                        var go = EditorUtility.CreateGameObjectWithHideFlags("ReplayPath", HideFlags.HideAndDontSave, typeof(LineRenderer));
                        objects.Add(go);
                        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                        var line = go.GetComponent<LineRenderer>();
                        line.sharedMaterial = mat;
                        line.widthMultiplier = 0.18f;
                        line.numCapVertices = 4;
                        line.numCornerVertices = 2;
                        line.alignment = LineAlignment.TransformZ;
                        line.positionCount = segment.Count;
                        line.SetPositions(segment.Select(x => x.p).ToArray());
                        var g = new Gradient();
                        g.SetKeys(
                            new[] { new GradientColorKey(Color.Lerp(startColor, endColor, segment[0].k), 0f),
                                    new GradientColorKey(Color.Lerp(startColor, endColor, segment[segment.Count - 1].k), 1f) },
                            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
                        line.colorGradient = g;
                    }
                    segment.Clear();
                }
                float dur = Mathf.Max(0.001f, s.Duration);
                Vector3? last = null;
                foreach (var p in s.Poses)
                {
                    var q = new Vector3(p.HeadPos.x, y, p.HeadPos.z);
                    if (last.HasValue && (q - last.Value).magnitude > TeleportMeters)
                    {
                        Flush();
                    }
                    if (segment.Count == 0 || (q - segment[segment.Count - 1].p).sqrMagnitude >= 0.15f * 0.15f)
                    {
                        segment.Add((q, (p.T - s.StartTime) / dur));
                    }
                    last = q;
                }
                Flush();

                // Start and end dots (and a dot for each teleport landing).
                Dot(objects, mat, new Vector3(s.Poses[0].HeadPos.x, y + 0.05f, s.Poses[0].HeadPos.z), startColor, 0.7f);
                var endPose = s.Poses[s.Poses.Count - 1].HeadPos;
                Dot(objects, mat, new Vector3(endPose.x, y + 0.05f, endPose.z), endColor, 0.7f);

                rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
                rt.Create();
                cam.targetTexture = rt;
                cam.aspect = 1f;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(size, size, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
                File.WriteAllBytes(png, tex.EncodeToPNG());
                return Path.GetFileName(png);
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                foreach (var obj in objects)
                {
                    if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
                }
            }
        }

        /// <summary>A head jump longer than this between samples is a teleport or a gap, not walking.</summary>
        private const float TeleportMeters = 2f;

        private static void Dot(List<UnityEngine.Object> objects, Material mat, Vector3 pos, Color color, float size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(90f, 0f, 0f));
            go.transform.localScale = Vector3.one * size;
            var m = new Material(mat) { color = color };
            go.GetComponent<Renderer>().sharedMaterial = m;
            objects.Add(m);
            objects.Add(go);
        }

        // -------------------------------------------------------------- digest

        private sealed class DigestRow
        {
            public string Pid, Condition, Source, Video = "", PathMap = "", Note = "";
            public float Duration, PathLength;
            public int Rooms, Exhibits, Teleports;
            public string RoomTimes = "", Opened = "";
            public bool MidDone;
        }

        private static DigestRow Digest(SessionReplayData s)
        {
            var row = new DigestRow
            {
                Pid = s.ParticipantId,
                Condition = s.Condition,
                Source = s.PoseSource,
                Duration = s.Duration,
            };
            for (int i = 1; i < s.Poses.Count; i++)
            {
                Vector3 a = s.Poses[i - 1].HeadPos, b = s.Poses[i].HeadPos;
                float step = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                if (step <= TeleportMeters) row.PathLength += step;
                else row.Teleports++;
            }
            var roomTime = new Dictionary<string, float>();
            string room = null;
            float since = 0f;
            var opened = new List<string>();
            foreach (var e in s.Events)
            {
                if (e.Type == "station_enter")
                {
                    if (room != null) Add(roomTime, room, e.T - since);
                    room = e.Target; since = e.T;
                }
                else if (e.Type == "station_exit" && room == e.Target)
                {
                    Add(roomTime, room, e.T - since);
                    room = null;
                }
                else if (e.Type == "object_activated" || e.Type == "panel_detail" || e.Type == "pdf_open")
                {
                    if (!opened.Contains(e.Target)) opened.Add(e.Target);
                }
                else if (e.Type == "mid_survey_returned" || e.Type == "quiz_complete")
                {
                    row.MidDone = true;
                }
            }
            if (room != null) Add(roomTime, room, s.EndTime - since);
            row.Rooms = roomTime.Count;
            row.RoomTimes = string.Join("; ", roomTime.Select(kv => $"{kv.Key}={kv.Value:0}s"));
            row.Exhibits = opened.Count;
            row.Opened = string.Join("; ", opened);
            return row;
        }

        private static void Add(Dictionary<string, float> d, string k, float v)
        {
            d[k] = (d.TryGetValue(k, out float x) ? x : 0f) + Mathf.Max(0f, v);
        }

        private static void WriteDigest(string dir, List<DigestRow> rows, List<string> skipped)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("pID,condition,pose_source,duration_s,walked_m,teleports,rooms_visited,time_per_room,exhibits_opened,exhibits,mid_questions_done,video,path_map,note");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    Csv(r.Pid), Csv(r.Condition), Csv(r.Source),
                    r.Duration.ToString("0.0", inv), r.PathLength.ToString("0.0", inv), r.Teleports.ToString(inv),
                    r.Rooms.ToString(inv), Csv(r.RoomTimes), r.Exhibits.ToString(inv), Csv(r.Opened),
                    r.MidDone ? "1" : "0", Csv(r.Video), Csv(r.PathMap), Csv(r.Note),
                }));
            }
            foreach (var s in skipped)
            {
                sb.AppendLine(",,,,,,,,,,,,," + Csv(s));
            }
            File.WriteAllText(Path.Combine(dir, "sessions_digest.csv"), sb.ToString(), new UTF8Encoding(false));
        }

        // -------------------------------------------------------------- pieces

        private static Camera NewCamera(List<UnityEngine.Object> objects)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("ReplayCamera", HideFlags.HideAndDontSave, typeof(Camera));
            objects.Add(go);
            AddUrpCameraData(go);
            var cam = go.GetComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.enabled = false;
            return cam;
        }

        private static GameObject Marker(List<UnityEngine.Object> objects, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.name = "ReplayController";
            UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.localScale = new Vector3(0.05f, 0.04f, 0.12f);
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var mat = new Material(shader) { color = color };
            go.GetComponent<Renderer>().sharedMaterial = mat;
            objects.Add(mat);
            objects.Add(go);
            go.SetActive(false);
            return go;
        }

        private static void Place(GameObject marker, bool show, Vector3 pos, Quaternion rot)
        {
            marker.SetActive(show);
            if (show) marker.transform.SetPositionAndRotation(pos, rot);
        }

        private static GameObject Overlay(List<UnityEngine.Object> objects, Camera cam, Options o,
            out Text top, out Text bottom)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("ReplayOverlay", HideFlags.HideAndDontSave,
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            objects.Add(go);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = cam.nearClipPlane + 0.01f;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);

            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            top = Label(go.transform, font, TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(1, 1), 26);
            bottom = Label(go.transform, font, TextAnchor.LowerCenter, new Vector2(0, 0), new Vector2(1, 0), 30);
            return go;
        }

        private static Text Label(Transform parent, Font font, TextAnchor anchor, Vector2 min, Vector2 max, int size)
        {
            var bar = new GameObject("Bar", typeof(RectTransform), typeof(Image));
            bar.hideFlags = HideFlags.HideAndDontSave;
            bar.transform.SetParent(parent, false);
            var br = (RectTransform)bar.transform;
            br.anchorMin = min; br.anchorMax = max;
            br.pivot = new Vector2(0.5f, min.y);
            br.sizeDelta = new Vector2(0, size * 1.9f);
            bar.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

            var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
            go.hideFlags = HideFlags.HideAndDontSave;
            go.transform.SetParent(bar.transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(18, 4); rt.offsetMax = new Vector2(-18, -4);
            var text = go.GetComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.alignment = anchor == TextAnchor.UpperLeft ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            return text;
        }

        private static void AddUrpCameraData(GameObject go)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = assembly.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData", false);
                if (t != null)
                {
                    if (go.GetComponent(t) == null) go.AddComponent(t);
                    return;
                }
            }
        }

        private static string FindFfmpeg(string given)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(given)) candidates.Add(given);
            string env = Environment.GetEnvironmentVariable("FFMPEG");
            if (!string.IsNullOrEmpty(env)) candidates.Add(env);
            candidates.AddRange(new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg",
                @"C:\ffmpeg\bin\ffmpeg.exe" });
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (dir.Length > 0) candidates.Add(Path.Combine(dir, Application.platform == RuntimePlatform.WindowsEditor ? "ffmpeg.exe" : "ffmpeg"));
            }
            return candidates.FirstOrDefault(File.Exists);
        }

        private static string Clock(float seconds)
        {
            seconds = Mathf.Max(0f, seconds);
            return $"{(int)(seconds / 60f)}:{(int)(seconds % 60f):00}";
        }

        private static string SrtTime(float seconds)
        {
            var ts = TimeSpan.FromSeconds(Mathf.Max(0f, seconds));
            return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
        }

        private static string Safe(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "participant";
        }

        private static string Csv(string s)
        {
            s ??= "";
            return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
