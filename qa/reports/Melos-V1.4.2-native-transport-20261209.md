# Melos V1.4.2 · 播放控制实测补充（2026-12-09）

这份补充只覆盖下载校验后的正式 V1.4.2、原装桌面卡控件、下表指定的本地文件场景。不覆盖在线内容、商业帐号、物理扬声器、Windows 10 或新候选版。此前的 [播放器总矩阵](https://github.com/Yourkaikai/Melos/blob/df8be2f01a3d643d23f781d9125f17fdf375adb2/qa/reports/Melos-V1.4.2-player-compat-20261209.md) 其它行不变。

## 证据口径

- 官方便携包 `Melos-V1.4.2-win-x64.zip` SHA-256 为 `61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2`。QA 分支没有 `src/` 改动，没有客户端插桩、发布、合并或操作用户设备。
- 原厂客户端状态和独立的实际音乐时钟才计入播放。标题、显示时间或 Windows 命令回执本身不计；浏览器控制还读回确切的实际事件。两个合成 WAV Alpha（440Hz）/Beta（660Hz）各 110 秒。
- 两台原生宿主的 Windows 音频服务运行，但没有任何活动输出设备。只在一次性 GitHub runner 中，将从 [VB-Audio 官网](https://vb-audio.com/Cable/) 取得的 Pack46（SHA-256 `BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90`）以原驱动签名、Microsoft 原 catalog 下的内核签名校验、Windows 正常 PnP 安装为实验端点。没有签名放宽、添加信任证书、不要求重启，也不建议用户为验收而装它。
- 两种宿主均实际加载 Microsoft 签名的 VB-Audio 3.5.2.0，已知两个 WAV 的真实 WASAPI 渲染客户端时钟各前进约 0.759–0.769 秒；回环没有检出音色，即使测得默认设备未静音。**端点和播放时钟有效，不代表已验声波或能听见。**

## 实际操作

| 环境 / 软件 | 已证实的真实用户入口 | 尚不能算通过 |
|---|---|---|
| Server 2025 x64，Tencent QQ Music 22.22 x86 | 原装 QQ 分开打开两首，串行确认 Native Next 切到 Beta、Previous 切回 Alpha。正式 Melos 卡片实际鼠标按 Play（10.705→12.596）、Pause（14.204→14.204，等最终读数）、Resume（14.204→16.015）、Next（Beta 1.891→3.181）、Previous（Alpha 1.721→3.311s）。[完整原始日志](https://github.com/Yourkaikai/Melos/actions/runs/48253648886/job/148129916863) | 无物理声音/PCM，未运行正式安装器升级或个人机器，未测在线曲库和账户。 |
| Win11 ARM64，Tencent QQ 22.22 x86 模拟 | QQ 自身两首实际时钟都推进，并先确认原厂双向切歌。正式 Melos x64 包的原生可见按钮经标准 UI Automation Invoke：Play 17.537→19.148、Pause 20.953→20.953、Resume 20.953→22.604、Next 到 Beta 1.891→3.361、Previous 回 Alpha 1.721→3.271s。[完整原始日志](https://github.com/Yourkaikai/Melos/actions/runs/48253648886/job/148129917204) | ARM 没把安全核验通过的物理鼠标命中算入，只证同一可见按钮经 UIA；无物理声音/PCM、未测在线曲库。 |
| Server 2025 x64，Google Chrome 158.0.8127.89 | 正式 Melos 真鼠标依次 Play/Pause/Resume/Next/Previous；Chrome 原网页实际时钟 +1.163/0.000/+1.160/+1.163/+1.160 秒，实际标题 Alpha→Beta→Alpha，Chrome 的 nexttrack/previoustrack 分开读回。卡片关闭后 Chrome 仍 +1.158 秒。[完整案](https://github.com/Yourkaikai/Melos/actions/runs/48250908401/job/148120770028) · [独立复现完整案](https://github.com/Yourkaikai/Melos/actions/runs/48252480595/job/148126043559) | 另有个别真实切歌后，卡片找不到对应新标题。三层取证的一次中五键已确实执行，Chrome 自己在播放 Alpha（15.844s），此刻 Windows 的 Chrome 会话未读到可归因的测试曲，Melos 卡还在但播放控件 disabled。不是仍显示旧歌，也不能仅凭这份证据认定问题起自 Melos。[三层取证案](https://github.com/Yourkaikai/Melos/actions/runs/48252480595/job/148126043877) |
| Server x64，Chrome → Edge 158.0.4370.45 → Chrome | 一次真卡片进程，暂停 Chrome 后从 Edge 真播、卡片换到 Edge 名，再点卡片暂停；Chrome 未动。回到 Chrome 真播，再点其卡片暂停，Edge 保持暂停且时钟不动。[两源独立读回](https://github.com/Yourkaikai/Melos/actions/runs/48251562493/job/148123377003) | 不等于同时播放时浏览器接管或所有第三方接管均能稳定通过。 |

## 独立资源观察

在同一 Server 2025 x64 上，用 Chrome 单首本地 WAV 循环播放，原版桌面卡保持可见 10 分钟，再实际按原关闭按钮并继续观察 10 分钟。卡片关闭后 Chrome 真时钟仍前进 +1.181 秒。Melos 数据每分钟采样；CPU 用每段首末常规样本的累计 CPU 秒除以同段秒数，**是单个逻辑核心的等效平均**，不是系统总 CPU 占用：

| 状态 | 私有内存 | 工作集 | 线程 | 单核等效平均 CPU |
|---|---:|---:|---:|---:|
| 卡片可见（10 点） | 78.1–90.0 MiB | 81.2–117.7 MiB | 33–36 | 4.28% |
| 卡片关闭，Chrome 继续播（10 点） | 82.8–85.5 MiB | 36.2–112.8 MiB | 33–37 | 0.23% |

本次未见持续增长。未验物理扬声器、歌词/GPU/高刷新全量负载、消费版 Windows 11 x64 或单阶段超过 35 分钟，不能推成所有机器的长期性能结论。[原始日志](https://github.com/Yourkaikai/Melos/actions/runs/48252129407/job/148124843638)

QQ 在两个单独原生文件入口后，原装播放器的试听列表实图显示 Alpha / Beta 共 2 首；x64 两首各自的底层时钟都前进。截图位于 [x64 原始 ZIP](https://github.com/Yourkaikai/Melos/actions/runs/48252744550/artifacts/16259222349)。**实图只证列表；完整五键的证据是上表清楚记录的各次原生时钟与换歌动作。** 两路径同时传入或仅 M3U8 时，QQ 试听列表实际曾只有 Alpha，不能把这种复现条件下的无换歌当成产品不支持。原厂在刚换歌或暂停时曾先发布旧时间、稍后才更新稳定值；保留日志里的所有读数，最终仅以稳定或持续推进的实际时钟判定。

## 独立复跑

- QQ 完整五键又连跑两轮，两种架构每台 10 次真实按键结果都由原厂独立时钟/标题逐个确认。方式仍是 [x64 鼠标](https://github.com/Yourkaikai/Melos/actions/runs/48254162138/job/148131626917) 与 [Win11 ARM 原版 UIA](https://github.com/Yourkaikai/Melos/actions/runs/48254162138/job/148131627222)。
- Chrome 在初始确实存在一条 Windows Chrome 会话。无端点对照里五键实际走通，但 Previous 后 Chromium 本地页仍在 15.79 秒播放，同一 Windows 原生探针可见的 Chrome 会话由 1 变 0，Melos 窗仍在而按钮禁用；签名虚拟端点对照另一次五键与关闭均通过。只能确认本次断点在 Windows 会话输入，不从两台独立短测推断缺端点是普遍根因。[普通环境](https://github.com/Yourkaikai/Melos/actions/runs/48253947304/job/148130915609) · [签名虚拟端点](https://github.com/Yourkaikai/Melos/actions/runs/48253947304/job/148130915173)
