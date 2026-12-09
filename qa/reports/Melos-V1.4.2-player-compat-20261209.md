# Melos V1.4.2 · Windows 播放器验收矩阵（2026-12-09）

| 口径 | 本次做法 |
| --- | --- |
| 被测版本 | 官方 V1.4.2 同标签代码（`87de4b108e848b898929a6796325bde43242093b`）和独立校验 SHA-256 的 x64 便携发行包。**标签适配层、发行包真实桌面卡和 Windows 会话各自取证**。 |
| 环境 | Windows Server 2025 x64，以及实测项标明的 Windows 11 ARM64。后者运行 x64 的 Melos 官方便携包。未用个人 Windows 或真实消费级 Windows x64 做全量。 |
| 用例 | 合成 WAV、无账号。原生播放器时钟前进才是播放证据，打开窗口、存在曲名/SMTC 会话或收到命令回执都不能替代。未测试在线曲库、实际红心账号、在线歌词和物理扬声器。 |

## 已取得播放证据

| 软件 | 平台和原厂版本 | 实测结论 |
| --- | --- | --- |
| Edge | Server x64 / Win11 ARM64，158.0.4370.45 | 两边真实本地播放、SMTC、同标签适配层暂停继续/前后切/精确定位通过；官方 V1.4.2 桌面卡曲名及按键暂停继续由网页时钟独立读回。[x64](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606472) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606494) |
| Chrome | Server x64，158.0.8127.89 | 真实本地播放、SMTC、同标签适配层暂停继续/前后切/定位通过；这一轮未验官方卡片。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606396) |
| Brave | Server x64 / Win11 ARM64 原生，1.100.62 | 原厂签名和 SHA 校验的 ZIP **解压运行**，不是静默安装；两边真实本地播放、SMTC、同标签适配层暂停继续/前后切/定位通过；官方 V1.4.2 桌面卡曲名及暂停继续由真实网页时钟读回。[x64](https://github.com/Yourkaikai/Melos/actions/runs/48201505264/job/147954708281) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48201505264/job/147954707944) |
| AIMP | Server x64，原厂安装 5.40.2731 | 真实本地播放经 AIMP 官方 Remote 原生通道，不靠 SMTC。正式卡片显示原曲名；暂停继续/切歌用独立 Remote 查。快速外部恢复的旧视图错滞留另有隔离修复和红→绿，**不是已发布功能**。[正式版取证](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606448) · [独立自然播放对照](https://github.com/Yourkaikai/Melos/actions/runs/48193996711/job/147928860380) · [修复候选](https://github.com/Yourkaikai/Melos/actions/runs/48196999394/job/147939284597) |
| VLC | Server x64，3.0.23 | 官方客户端可播放本地 WAV（自带 RC 时钟 0→3 秒），**默认**配置未看到本来源 SMTC，未证 Melos 协同；不能据此否定其他设置或主机。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606434) |

## 已到安装、启动或真实 UI，尚无完整的本地播放 → Melos 链

| 软件 | 实测到哪一步 |
| --- | --- |
| foobar2000 2.26.3 | Server x64 官方签名安装启动。stock Foobar 自己报告 `0x80070490`，本地声音路径未跑起来；未把它计作 Melos 不兼容，未声称 beefweb 已验。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606633) |
| MusicPlayer2 2.78 | Server x64 和 Win11 ARM64 模拟 x64：官方 ZIP 真客户端报曲名；Melos 真卡片显示曲名和红心，点击未见原厂收藏文件改变，真实播放时钟未前进。不能宣称红心闭环或断定消费版有 bug。[Server](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606441) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48191889731/job/147921606071) |
| 洛雪 2.12.7 | 官方 SHA pin、NSIS 安装并起窗，Server x64 与 Win11 原生 ARM64。两边真实首次 UI 明示“需签署许可协议才可继续”，未代人接受；未导入也未播放。[x64](https://github.com/Yourkaikai/Melos/actions/runs/48199307679/job/147947198655) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48199307679/job/147947198098) |
| Any Listen 0.11.0-beta.1 | 官方 SHA pin、NSIS 安装并起窗；Server x64 与 Win11 原生 ARM64。实际右键菜单可触发 Add local files；两机没有识别到可受控的原生文件选择器，未把 CLI/导入未追加当成 Melos 失败。[x64](https://github.com/Yourkaikai/Melos/actions/runs/48199307679/job/147947198475) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48199307679/job/147947198375) |
| MusicBee 3.7.9796 | 作者给的官方便携档、密档由原厂签名 MEGAcmd 公开下载。Server x64 实跑 x86 的 stock 和加入上游 1.0 SMTC 插件的独立配置；Win11 ARM 加插件 x86 进程启动。之前合成 M3U 未进库；**DLL 已放入目录，不代表已成功加载或播放**。[stock](https://github.com/Yourkaikai/Melos/actions/runs/48198981959/job/147946058699) · [插件](https://github.com/Yourkaikai/Melos/actions/runs/48198981959/job/147946058603) · [ARM 插件配置](https://github.com/Yourkaikai/Melos/actions/runs/48198981959/job/147946058576) |
| PotPlayer | Kakao 签名安装包，解出并启动播放器主体，未跑附加安装项；可验证进程为 x64／原生 ARM64，播放器二进制版本字段无有效值。初始 M3U/Synthetic input 无 SMTC/Melos 读回。[Server](https://github.com/Yourkaikai/Melos/actions/runs/48198981959/job/147946058511) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48198981959/job/147946058493) |
| Apple Music 1.1792.39942.0 | Microsoft Store 原厂包在 Server x64 和 Win11 原生 ARM64 注册、启动，真实首开停在 License Agreement（Agree/Decline），没有代接受。未测试已同意条款后本地导入，介质适配结论未出。[x64](https://github.com/Yourkaikai/Melos/actions/runs/48202263130/job/147957300472) · [ARM64](https://github.com/Yourkaikai/Melos/actions/runs/48202263130/job/147957300759) |
| Arc 1.135.0.285 | Win11 ARM64 通过原厂 AppInstaller 签名注册 x64 包，真起窗看到 Sign In to Arc，未登录未播。[实证](https://github.com/Yourkaikai/Melos/actions/runs/48199005565/job/147946142754) · [原厂说明：已关闭新注册，2026-12-22 退役](https://resources.arc.net/hc/en-us/articles/19337669022103-Arc-for-Desktop-macOS-and-Windows) |
| Spotify 1.3.12.2781 | Server x64 官方签名安装并启动，未登录。无合成 WAV 或同来源 SMTC/Melos 证据。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48198982137/job/147946059085) |
| 汽水 3.9.0 | Server x64 官方抖音签名安装包安全解包，原始播放器真起窗。只用本地内容，未登录，未见合成 WAV 或 SMTC/Melos 证据。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48198982137/job/147946058907) |
| 网易云 3.1.38.205386 | Server x64 官方网易签名包安全解包，客户端进程启动但弹窗名 ERROR；**未验证完整正式安装**和后续本地播放，不能当作网易云适配失败。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48198982137/job/147946059448) |
| 酷我 9.3.9.0 | 复测从原厂 Windows 按钮完整下载并验证北京酷我签名，安全解包，已取到同签名的 x86 客户端并看到实际「酷我音乐」窗口。未证合成 WAV 及同来源 SMTC/Melos。[下载/校验](https://github.com/Yourkaikai/Melos/actions/runs/48200769731/job/147952219793) · [实际起窗](https://github.com/Yourkaikai/Melos/actions/runs/48205378471/job/147967864252) |

## 官网或渠道边界

| 软件 | 已核实的边界 |
| --- | --- |
| QQ 音乐 | 原厂公开下载页列 22.8.2；已试直链 404，Windows runner 真正下载按钮未成功取得原包，未安装或播放。[官方下载页](https://y.qq.com/download/download.html) · [下载按钮复测](https://github.com/Yourkaikai/Melos/actions/runs/48200769731/job/147952220258) |
| 酷狗标准版 | 官方页面列 V20.1.61。经同一官方 HTTPS 链的已观察 CDN 转发下载，验证到酷狗厂签和标准版 20.1.61.28014。安全抽取原包后播放器进程未保持运行；未跑完整安装器，不能断言 Melos 不兼容。[官方](https://download.kugou.com/pc.html) · [验证/启动](https://github.com/Yourkaikai/Melos/actions/runs/48205378471/job/147967864280) |
| 波点 | 原厂酷我子域可识别，尝试原厂 PC 包渠道返回 HTTP 403；没有改区域、找镜像或换移动版。[官方](https://bodian.kuwo.cn/) · [日志](https://github.com/Yourkaikai/Melos/actions/runs/48198982137/job/147946058464) |
| YouTube Music PWA | 原站、官方 manifest、Chrome 原生 Install app 确认界面皆观察到；确认按钮未可靠执行，未声称装上或播放。[日志](https://github.com/Yourkaikai/Melos/actions/runs/48205284863/job/147967547213) |
| 椒盐 | [原厂项目](https://github.com/Moriafly/SaltPlayerSource) 指向 Windows Store / Steam，两条正式 Windows 路需购买；未花钱、未入第三方群或抓移动包冒充。 |
| Firefox | 前序独立检查记录了启动与本地页面，但没有同来源 Windows SMTC；因未在这批矩阵重新测，不能把浏览器普遍兼容作结论。 |

额外只对有明确替代入口的 Any Listen、MusicBee/PotPlayer 再试原生文件拖放或单 WAV，结果以设备实际媒体时钟和逐项日志认定，不将 CI 状态“绿”作为兼容资格。**未碰个人设备、未合并或发布。**
