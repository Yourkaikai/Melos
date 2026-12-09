# Official release startup package checks

These are disposable package-entry probes, not a Windows support release. The repository application, installer sources, and shipped package metadata are left untouched. No customer computer, files, individual account, report, or credentials are used. Each download is an exact pinned public asset from this repository. No guessed dependency binaries are installed. Event evidence consists of application event IDs/providers during the isolated test, and Windows own-window results.

The available **Windows Server x64** runners are diagnostic proxies, not Windows 10 22H2 or Windows 11 x64. Keep actual 19045 client results separate when available.

- Extract the full official V1.4.2 portable archive and open its exact EXE under a new separate profile.
- Install the official V1.4.2 Setup per-user and invoke the **actual generated Start menu shortcut** without hidden arguments. Assert the running app appears at the expected path, survives; independently check the first entry's UI, the harmless repeat click handing activation to the existing process, and no new abnormal log. Ordinary initial tray-only startup is not equated with a crash.
- Install official V1.4.1 into a separate position, get first-run data, and lay the official V1.4.2 installer over the existing app in the same folder. Re-open the real shortcut, distinguish it from fresh Setup, and require profile sentinel and exact new executable integrity.
- These use the **official silent install variant**. The missing-prerequisite branch of the interactive wizard, actual standard Windows 10 user account/UAC, live restart manager and physical taskbar/volume interactions are deliberately not claimed here. A missing system runtime must not be manufactured by altering or uninstalling host system DLLs. The app/fixture is isolated and network-blocked by exact process only.
