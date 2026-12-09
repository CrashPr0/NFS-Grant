// In-page reader for links and PDFs opened from inside a headset.
//
// A WebXR immersive session shows ONLY the WebGL scene: the browser cannot
// draw a web page, a PDF, or another tab inside it, so a link opened from VR
// used to land in a tab the participant could not see. C# therefore ends the
// immersive session first (BrowserTab.OpenReader) and this puts the page in a
// full-window reader over the study page, which the headset's flat browser
// view then shows. The study tab, and the session, stay open underneath.
//
//  - "Back to the hall" closes the reader; press the page's VR button to
//    re-enter (a browser only lets a user gesture start an immersive session).
//  - "Open in new tab" is a real anchor click, so popup blockers allow it.
//    Some sites refuse to be framed and the frame would stay blank; C#
//    passes an empty frame URL for the known ones (BrowserTab.ToFrameable)
//    and the reader shows a notice pointing at this button instead.
//
// Survey mode (lockedFlag = 1, used for the mid-study questions): the survey
// can't be abandoned by accident. "Back to the hall", Escape and the browser's
// own Back are disabled until the survey reports it was submitted, because a
// participant who left early had no way to reopen it from inside the headset
// and the study could not continue. Qualtrics' End of Survey redirects to
// StreamingAssets/survey-done.html, which tells this page by postMessage
// (framed; works even when the study is hosted on another site, such as VERA)
// or localStorage (own tab, same site only). So a participant can never be
// trapped, the button also comes back when the frame loads a second time (the
// redirect, wherever it points) or after two minutes (redirect not set up).
mergeInto(LibraryManager.library, {
  NSFGrantSurveySubmitted: function () {
    return (window.nsfSurveyState && window.nsfSurveyState.submitted) ? 1 : 0;
  },

  NSFGrantShowReader: function (frameUrlPtr, openUrlPtr, titlePtr, lockedFlag) {
    var locked = lockedFlag !== 0;
    var frameUrl = UTF8ToString(frameUrlPtr);
    var openUrl = UTF8ToString(openUrlPtr);
    var title = UTF8ToString(titlePtr);

    // Survey bookkeeping: one listener pair for the page's lifetime.
    var state = window.nsfSurveyState || (window.nsfSurveyState = { submitted: 0, unlock: null });
    if (!window.nsfSurveyListening) {
      window.nsfSurveyListening = true;
      var markDone = function () {
        window.nsfSurveyState.submitted = 1;
        if (window.nsfSurveyState.unlock) window.nsfSurveyState.unlock(true);
      };
      window.addEventListener('message', function (e) {
        // Trust only the page inside the reader's own frame. Its site may
        // differ from ours (the study can be hosted on VERA).
        var f = document.querySelector('#nsf-reader iframe');
        if (f && e.source === f.contentWindow && e.data && e.data.nsfSurvey === 'submitted') markDone();
      });
      window.addEventListener('storage', function (e) {
        if (e.key === 'nsf_mid_submitted' && e.newValue) markDone();
      });
    }
    if (locked) {
      state.submitted = 0;
      try { window.localStorage.removeItem('nsf_mid_submitted'); } catch (e) { /* storage blocked */ }
    }
    state.unlock = null;

    // Give the mouse back first. The hall holds pointer lock for mouse-look,
    // and while it does the cursor is hidden and clicks can't reach the page
    // or video shown here, so a viewer had to press Esc before they could
    // press play. (The hall notices the release and frees its own cursor.)
    try {
      if (document.pointerLockElement) document.exitPointerLock();
    } catch (e) { /* nothing held, or the browser refused: harmless */ }

    var old = document.getElementById('nsf-reader');
    if (old && old.parentNode) old.parentNode.removeChild(old);

    var root = document.createElement('div');
    root.id = 'nsf-reader';
    root.setAttribute('role', 'dialog');
    root.style.cssText = 'position:fixed;left:0;top:0;right:0;bottom:0;z-index:2147483000;' +
      'display:flex;flex-direction:column;background:#12161d;color:#eef1f6;' +
      'font-family:system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;';

    var bar = document.createElement('div');
    bar.style.cssText = 'display:flex;flex-wrap:wrap;align-items:center;gap:12px;' +
      'padding:12px 16px;background:#1b2230;border-bottom:2px solid #009edc;';

    var heading = document.createElement('div');
    heading.textContent = title || 'Exhibit link';
    heading.style.cssText = 'flex:1 1 220px;font-size:20px;font-weight:600;' +
      'overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';

    var btnCss = 'font:inherit;font-size:20px;font-weight:600;padding:14px 22px;border-radius:10px;' +
      'border:0;cursor:pointer;color:#fff;text-decoration:none;display:inline-block;';

    var newTab = document.createElement('a');
    newTab.textContent = 'Open in new tab';
    newTab.href = openUrl;
    newTab.target = '_blank';
    newTab.rel = 'noopener noreferrer';
    newTab.style.cssText = btnCss + 'background:#2b3a55;';

    var back = document.createElement('button');
    back.type = 'button';
    back.textContent = 'Back to the hall';
    back.style.cssText = btnCss + 'background:#009edc;';

    bar.appendChild(heading);
    bar.appendChild(newTab);
    bar.appendChild(back);
    if (locked) back.style.display = 'none';

    var hint = document.createElement('div');
    hint.textContent = 'To go back into the headset, press Back to the hall, then the VR button. ' +
      'If this page stays blank, the site does not allow viewing here: use Open in new tab.';
    hint.style.cssText = 'padding:8px 16px;font-size:15px;color:#aab4c3;background:#171d29;';
    if (locked) {
      hint.textContent = 'Answer the questions and press Submit on the last page. ' +
        'This screen stays open until they are submitted.';
    }

    var frame;
    if (frameUrl) {
      frame = document.createElement('iframe');
      frame.src = frameUrl;
      frame.title = title || 'Exhibit link';
      // Origin only: YouTube's embed refuses to play without a referrer
      // (error 153), and the full URL would leak ?pid= to the framed site.
      frame.referrerPolicy = 'strict-origin';
      frame.setAttribute('allow', 'fullscreen; autoplay; encrypted-media; picture-in-picture');
      frame.style.cssText = 'flex:1 1 auto;width:100%;border:0;background:#fff;';
      var loads = 0;
      frame.addEventListener('load', function () {
        loads += 1;
        // The first load is the survey; a second is the End of Survey redirect.
        if (locked && loads >= 2) unlock(false);
      });
    } else {
      // A site known to refuse framing: say so up front rather than show
      // an empty white box.
      hint.textContent = 'To go back into the headset, press Back to the hall, then the VR button.';
      frame = document.createElement('div');
      frame.style.cssText = 'flex:1 1 auto;display:flex;flex-direction:column;align-items:center;' +
        'justify-content:center;gap:24px;padding:32px;text-align:center;';
      var msg = document.createElement('div');
      msg.textContent = 'This website can\'t be shown inside the study page. ' +
        'Open it in a new tab, then come back to this tab when you are done.';
      msg.style.cssText = 'max-width:640px;font-size:22px;line-height:1.45;';
      var bigTab = newTab.cloneNode(true);
      bigTab.style.cssText = btnCss + 'background:#009edc;font-size:24px;padding:18px 30px;';
      var host = document.createElement('div');
      try { host.textContent = new URL(openUrl).hostname; } catch (e) { host.textContent = openUrl; }
      host.style.cssText = 'font-size:16px;color:#aab4c3;';
      frame.appendChild(msg);
      frame.appendChild(bigTab);
      frame.appendChild(host);
    }

    var guarding = locked;
    var releaseTimer = 0;
    function onPop() { if (guarding) history.pushState({ nsfReader: 1 }, '', window.location.href); }
    function onLeave(e) { if (guarding) { e.preventDefault(); e.returnValue = ''; } }
    function unlock(submitted) {
      if (submitted && !guarding) {
        hint.textContent = 'Thank you - your answers were submitted. Press Back to the hall, then the VR button.';
      }
      if (!guarding) return;
      guarding = false;
      clearTimeout(releaseTimer);
      back.style.display = '';
      hint.textContent = submitted
        ? 'Thank you - your answers were submitted. Press Back to the hall, then the VR button.'
        : 'Finished? Make sure you pressed Submit, then Back to the hall and the VR button.';
    }
    function close() {
      if (guarding) return;
      document.removeEventListener('keydown', onKey, true);
      window.removeEventListener('popstate', onPop);
      window.removeEventListener('beforeunload', onLeave);
      if (state.unlock === unlock) state.unlock = null;
      if (root.parentNode) root.parentNode.removeChild(root);
    }
    function onKey(e) { if (e.key === 'Escape') { if (guarding) e.preventDefault(); else close(); } }
    back.addEventListener('click', close);
    document.addEventListener('keydown', onKey, true);
    if (locked) {
      // The browser's own Back would leave the study page (and the survey).
      try { history.pushState({ nsfReader: 1 }, '', window.location.href); } catch (e) { /* ignore */ }
      window.addEventListener('popstate', onPop);
      window.addEventListener('beforeunload', onLeave);
      state.unlock = unlock;
      releaseTimer = setTimeout(function () { unlock(false); }, 120000);
    }

    root.appendChild(bar);
    root.appendChild(hint);
    root.appendChild(frame);
    document.body.appendChild(root);
  }
});
