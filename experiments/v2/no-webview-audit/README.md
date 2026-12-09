# V2 Spike 5: own-process browser dependency audit

This is a narrow, disposable Windows QA experiment. It re-runs the exact previously tested Spike 2 and Spike 4 source commits. The action neither changes their code nor ships any binary. Primary evidence is (1) real success of the associated window/media and native UIA/IPC flows, (2) ordinary and delay-load PE import tables, and (3) actual process-start and image-load ETW records. The latter record transient behavior rather than relying on periodic module lists.

ETW uses a private Process/Image file session on an isolated CI desktop. A canary loads and immediately unloads its own fresh DLL and spawns a short-lived child. Zero known browser matches is not accepted unless both canaries really appear, event loss is explicitly zero, and the expected prototype instances and mapped modules are present. Only the scoped own-process evidence and basename-only modules are uploaded. No raw trace, command lines, release archive, actual browser profile or binaries are uploaded.

This is not a compatibility claim for games, protected programs, anti-cheat, all Windows, third-party brokers, or untested product paths. No debugging, process injection, network interception or privileged external process action occurs.

- [Microsoft ETW](https://learn.microsoft.com/en-us/windows/win32/etw/event-tracing-tools)
- [Windows delay imports](https://learn.microsoft.com/en-us/cpp/build/reference/linker-support-for-delay-loaded-dlls)
