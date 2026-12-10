using System;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Video;
using NSFGrant.Logging;

namespace NSFGrant.Core
{
    /// <summary>
    /// Plays an exhibit's video inside the headset. A YouTube page can't be
    /// shown in an immersive WebXR session (and YouTube's terms don't allow
    /// pulling its stream), so the exhibit's video plays from our own hosted
    /// copy instead: <c>StudyProtocol.ExhibitVideoBaseUrl + &lt;YouTube id&gt;.mp4</c>.
    /// Unity's VideoPlayer draws it into <see cref="Texture"/>, which
    /// VRSurveyPanel shows on its world-space panel with Play/Pause, Restart
    /// and Close.
    ///
    /// Copies are only hosted with the owner's permission (see
    /// docs/EXHIBIT_VIDEOS.md). Without one the copy fails to load and the
    /// panel offers the original on YouTube, which leaves VR.
    ///
    /// Opening and closing are logged (video_open / video_close with the
    /// seconds watched), like content_browser_open in the Quest app.
    /// </summary>
    public static class VideoBridge
    {
        public enum Status { Idle, Loading, Ready, Error }

        public const int TexWidth = 1280;
        public const int TexHeight = 720;

        /// <summary>Longest wait for the copy to start before offering YouTube instead.</summary>
        private const float LoadTimeoutSeconds = 15f;

        /// <summary>Where hosted copies live (a base URL ending in "/"); overridable for tests.</summary>
        public static string BaseUrl = StudyProtocol.ExhibitVideoBaseUrl;

        public static bool IsActive => State != Status.Idle;
        public static Status State { get; private set; } = Status.Idle;
        public static string Title { get; private set; }
        /// <summary>The exhibit's original link (YouTube).</summary>
        public static string SourceUrl { get; private set; }
        /// <summary>The hosted copy being played.</summary>
        public static string CopyUrl { get; private set; }
        public static RenderTexture Texture { get; private set; }
        public static bool IsPlaying => _player != null && _player.isPlaying;
        public static bool Ended { get; private set; }
        public static double LengthSeconds => _player != null && _player.length > 0 ? _player.length : 0;
        public static string ErrorText { get; private set; }

        private static VideoPlayer _player;
        private static float _openedAt, _loadDeadline;
        private static string _sourceId;

        private static readonly Regex YouTubeIdPattern = new Regex(
            @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/)|youtu\.be/)([A-Za-z0-9_-]{11})",
            RegexOptions.IgnoreCase);

        /// <summary>The 11-character video id of a YouTube link, else null.</summary>
        public static string YouTubeId(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var m = YouTubeIdPattern.Match(url);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>True for a YouTube link when hosted copies are configured.</summary>
        public static bool CanOpen(string url) =>
            !string.IsNullOrEmpty(BaseUrl) && YouTubeId(url) != null;

        public static void Open(string url, string title = null, string sourceId = null)
        {
            if (!CanOpen(url)) return;
            Close();

            string id = YouTubeId(url);
            SourceUrl = url;
            CopyUrl = BaseUrl + id + ".mp4";
            Title = string.IsNullOrEmpty(title) ? "Video" : title;
            _sourceId = string.IsNullOrEmpty(sourceId) ? id : sourceId;
            Ended = false;
            ErrorText = null;
            _openedAt = Time.unscaledTime;
            _loadDeadline = Time.realtimeSinceStartup + LoadTimeoutSeconds;
            State = Status.Loading;
            StudyEventLogger.Instance?.LogEvent("video_open", _sourceId, CopyUrl);

            if (Texture == null)
            {
                Texture = new RenderTexture(TexWidth, TexHeight, 0) { name = "ExhibitVideo" };
                Texture.Create();
            }
            ClearTexture();

            var go = new GameObject("ExhibitVideoPlayer");
            if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(go);
            _player = go.AddComponent<VideoPlayer>();
            _player.playOnAwake = false;
            _player.source = VideoSource.Url;
            _player.url = CopyUrl;
            _player.renderMode = VideoRenderMode.RenderTexture;
            _player.targetTexture = Texture;
            _player.aspectRatio = VideoAspectRatio.FitInside;
            _player.audioOutputMode = VideoAudioOutputMode.Direct;
            _player.isLooping = false;
            _player.skipOnDrop = true;
            _player.prepareCompleted += OnPrepared;
            _player.errorReceived += OnError;
            _player.loopPointReached += OnEnded;
            _player.Prepare();
        }

        private static void OnPrepared(VideoPlayer p)
        {
            if (p != _player) return;
            State = Status.Ready;
            p.Play();
        }

        private static void OnError(VideoPlayer p, string message)
        {
            if (p != _player) return;
            Fail(message);
        }

        private static void OnEnded(VideoPlayer p)
        {
            if (p == _player) Ended = true;
        }

        private static void Fail(string reason)
        {
            ErrorText = reason;
            State = Status.Error;
            StudyEventLogger.Instance?.LogEvent("video_unavailable", _sourceId ?? "", $"{CopyUrl};{reason}");
            DestroyPlayer();
        }

        /// <summary>Called every frame while open: gives up on a copy that never starts.</summary>
        public static void Tick()
        {
            if (State == Status.Loading && Time.realtimeSinceStartup > _loadDeadline)
            {
                Fail("timed out");
            }
        }

        public static void TogglePause()
        {
            if (_player == null || State != Status.Ready) return;
            if (_player.isPlaying)
            {
                _player.Pause();
            }
            else
            {
                if (Ended) { _player.time = 0; Ended = false; }
                _player.Play();
            }
        }

        public static void Restart()
        {
            if (_player == null || State != Status.Ready) return;
            Ended = false;
            _player.time = 0;
            _player.Play();
        }

        public static void Close()
        {
            if (State == Status.Idle) return;
            StudyEventLogger.Instance?.LogEvent("video_close", _sourceId ?? "",
                $"seconds_open={Time.unscaledTime - _openedAt:0.0};" +
                $"played_to_s={(_player != null ? _player.time : 0):0.0};state={State}");
            DestroyPlayer();
            State = Status.Idle;
        }

        /// <summary>m:ss of a time in seconds.</summary>
        public static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        }

        private static void DestroyPlayer()
        {
            if (_player == null) return;
            _player.prepareCompleted -= OnPrepared;
            _player.errorReceived -= OnError;
            _player.loopPointReached -= OnEnded;
            _player.Stop();
            var go = _player.gameObject;
            _player = null;
            if (Application.isPlaying) UnityEngine.Object.Destroy(go);
            else UnityEngine.Object.DestroyImmediate(go);
        }

        private static void ClearTexture()
        {
            var prev = RenderTexture.active;
            RenderTexture.active = Texture;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = prev;
        }
    }
}
