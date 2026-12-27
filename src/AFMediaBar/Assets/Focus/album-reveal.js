(() => {
  'use strict';

  // Keep only the outgoing words while the live stage changes colour.
  // Neither artwork nor delayed lyric metadata should start a second fade.
  window.createTrackFade = (stage, page, releaseOutgoing) => {
    let outgoing;

    function clear() {
      if (!outgoing) return;
      // Clear pixels before removing the CSS mask, even when frames are throttled.
      releaseOutgoing?.();
      outgoing.cancel();
      outgoing = null;
      stage.classList.remove('is-changing-track');
    }

    function update(previous, current, canFade) {
      if (!current.isConnected || !current.isPlaying) {
        clear();
        return;
      }
      if (previous.trackId === current.trackId) return;
      clear();
      if (!canFade || !previous.isConnected || previous.trackId == null || current.trackId == null) return;

      stage.classList.add('is-changing-track');
      const fade = page.animate([{ opacity: 1 }, { opacity: 0 }],
        { duration: 310, easing: 'cubic-bezier(.42,0,.62,1)' });
      outgoing = fade;
      fade.onfinish = () => {
        if (outgoing === fade) clear();
      };
    }

    return { update, clear, get active() { return Boolean(outgoing); } };
  };
})();
