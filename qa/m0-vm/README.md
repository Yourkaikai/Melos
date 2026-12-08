# Installed-candidate acceptance (isolated Windows QA)

This harness can run only on the disposable Windows runners for this QA branch. It does not change the main branch or any engineering branch, create a tag/release, or upload an installer. It publishes only a short-lived, explicitly listed set of evidence files.

The workflow will not start until a reviewed candidate-lock.json is committed here. The lock must contain schemaVersion: 1, approved: true, releaseBase, updaterBase, minMSTest (no lower than 1485), and ordered overlays [{name, approvedTip}]. Pin every source object to an exact 40-character commit hash. Put only approved production deltas in this lock; separately validated prototypes are not installed-product claims.

Each Windows job assembles the same ordered source in a disposable local clone. Git conflicts, wrong ancestors or unclean source stop the run; no pushing or partial fallback. Each job builds its own package and validates the exact content it actually installs against the same job's publish output. Compare source tree hashes across jobs; compare installer hashes only within a job.

* Fast gates: entire repository MSTest solution, private installer, clean install, exact installed payload, settings search and one-instance activation via Windows UI Automation, uninstall, direct in-place install on top of official V1.4.2 in the old path, wait-for-old-PID and automatic relaunch, selected synthetic settings survival. The wait-and-relaunch test is not a click-to-download/update test.
* Long gate: same VM baseline with official V1.4.2 idle for four minutes, then exact candidate install and 40 minutes of idle measurements (private bytes, working set, threads, handles, CPU). The settings window is exercised after, not during, the idle sample. The long and fast jobs do not rely on binary transfer between jobs.
* Compare process data only; no claims about low-end physical hardware, GPU, sustained battery or playback, Windows client shell versions, third-party player controls, or all UI pages. Error/watchdog counts and crash metadata are recorded, not raw logger payloads or host credentials.
