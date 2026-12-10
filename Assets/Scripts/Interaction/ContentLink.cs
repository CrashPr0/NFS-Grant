using UnityEngine;
using NSFGrant.Core;
using NSFGrant.Logging;

namespace NSFGrant.Interaction
{
    /// <summary>
    /// Attaches an external resource URL to an interactable exhibit
    /// (video kiosk, report display, 360 tour, toolkit). Opening is logged
    /// as a content_link_open event; on desktop the link opens in the
    /// browser, on WebGL in a new tab (NSFGrantOpenUrl.jslib), in the Quest
    /// app in an in-headset browser panel (VRWebPanel).
    /// </summary>
    public class ContentLink : MonoBehaviour
    {
        [SerializeField] private string url;

        public string Url
        {
            get => url;
            set => url = value;
        }

        public void Open()
        {
            var interactable = GetComponent<InteractableObject>();
            StudyEventLogger.Instance?.LogEvent(
                "content_link_open",
                interactable != null ? interactable.ObjectId : gameObject.name,
                url);

            if (string.IsNullOrEmpty(url))
            {
                return;
            }
            if (VRWebPanel.Supported)
            {
                // Quest app: in-headset browser tab, so the participant
                // stays in the hall.
                VRWebPanel.Open(url, interactable != null ? interactable.ObjectId : gameObject.name);
                return;
            }
            // New tab on a flat browser (study page and session stay open);
            // in a WebXR headset it queues a "leave VR?" confirmation.
            BrowserTab.Open(url, TitleFor(url));
        }

        /// <summary>
        /// A readable title for the link, from the exhibit text that names it
        /// (the line after the heading, e.g. "Why quality education matters
        /// (UN)"); null when no exhibit names it.
        /// </summary>
        private static string TitleFor(string link)
        {
            foreach (var s in NSFGrant.Content.SdgContentLibrary.Stations)
            {
                string text = s.VideoUrl == link ? s.VideoText : s.InteractiveUrl == link ? s.InteractiveText : null;
                if (string.IsNullOrEmpty(text)) continue;
                string[] lines = text.Split('\n');
                string line = (lines.Length > 1 ? lines[1] : lines[0]).Trim().Trim('"');
                return line.Length > 0 ? line : null;
            }
            return null;
        }
    }
}
