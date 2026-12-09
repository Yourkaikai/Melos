# AIMP 5.40 Passive Resume Regression

The hosted Windows test uses the same signed AIMP 5.40.2731 installer and publisher-pinned SDK as the prior player investigation. It observes three actual layers independently: AIMP's direct Remote state and position; the real provider's event before source selection; and the final published Melos snapshot. A short original WAV is played naturally from zero to ~6 seconds, paused with Melos, and manually resumed **inside the AIMP client** using its documented local CLI or the official guarded Remote command (never using an account, a fabricated Windows session, or a seek). There are three quick races and a positive control allowed to wait for a genuine provider pause.

Only observations on the identical audio track count. A test cannot pass without the native player and raw provider both publishing later real playback. Once the provider publishes the live state, the final snapshot must follow within 500 ms and still agree at the end. The test intentionally fails if the displayed pause remains after the real provider is already playing. These are data-layer assertions with a real AIMP, not a claim about speakers or packaged UI. No app, driver, or SDK package is uploaded.

Run artifacts contain NDJSON and the observed Windows SKU. The official AIMP SDK and binary are loaded only in the isolated runner. Existing main/QA/package behavior is not changed by adding this harness.

## Real control regression
The second hosted job starts the production WPF App in a disposable profile, acquires the real mounted taskbar and opens the full panel through its normal request. A routed WPF button click is automated; the glyph dependency property and action label are read from the actual controls, not inferred from the service. This is not a hardware click, retail OS parity or screenshot test.

The official AIMP client plays the same fixture. The real provider's lyric cache supplies synthetic text only so the panel's active line can be observed crossing 7.15 seconds without a third-party lookup. Native state, native position and the service remain unmodified by that fixture. Both surfaces exercise fast native resume (requires no provider pause echo), a sustained observed pause (remains still, then recovers), and a rapid second click (must resume the player even without a pause echo before that second click). A closed panel is reacquired through the normal capsule path rather than reused.

The change is scoped by direct AIMP Remote provenance, not the app name. Keep local absolute click intent while the next native read is pending; do not substitute that intent for the glyph or lyric clock. The polling rate, Apple Music, QQ Music and unrelated GSMTC behavior are unchanged.
