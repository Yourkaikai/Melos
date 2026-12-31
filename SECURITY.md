> The English documentation is provided in the second half of this document.

# 安全策略

## 支持的版本

| 版本 | 是否支持 |
| --- | --- |
| 最新正式版 | 是 |

## 报告安全漏洞

如果 Melos 的源码仓库已启用 GitHub 私密漏洞报告，请在其「Security」页提交。也可通过原分发渠道向 Melos 维护者索取私密联系方式。

请勿在公开 Issue 中包含漏洞利用细节、用户隐私信息或未公开的概念验证代码。如果私密漏洞报告功能不可用，请创建一个不包含敏感细节的简短 Issue，向维护者索取私密联系方式。

请提供受影响的 Melos 版本、Windows 版本、影响范围、复现条件及可行的缓解建议。确认问题后，维护者将通过私密渠道协调处理。

## 安全范围说明

Melos 以当前用户身份运行，使用本地 Windows 媒体、音频、注册表和任务栏 API。在线歌词以及播放器的账号联动会与对应的平台服务通信。

「随播放器启动」和 SPW Lyrics 默认关闭。前者经你选择后登记当前用户的登录启动项，在本机检查所选播放器的进程。后者只向指定的本机端口发送访问令牌，以只读方式接收歌词和播放状态。请核实端口，不要分享令牌或包含令牌的截图。详见[设置与数据范围](docs/PLAYER_SETTINGS.md)。

---

# Security Policy



## Supported Versions

| Version | Supported |
| --- | --- |
| Latest stable release | Yes |

## Reporting a Vulnerability

If private vulnerability reporting is enabled for the Melos source repository, use its GitHub Security tab. You can also request a private contact channel from the Melos maintainer through the original distribution channel.

Do not include exploit details, private user information, or unpublished proof-of-concept code in a public Issue. If private vulnerability reporting is unavailable, open a minimal Issue asking the maintainer for a private contact channel without disclosing sensitive details.

Include the affected Melos version, Windows version, impact, reproduction conditions, and any proposed mitigation. The maintainer will coordinate confirmed issues privately.

## Scope Notes

Melos runs as the current user and works with local Windows media, audio, registry, and taskbar APIs. Online lyrics and account integrations communicate with their respective services.

Starting with a player and SPW Lyrics are off by default. The former registers a sign-in entry for the current user and checks locally for the chosen player process. The latter sends a token to the specified loopback port to read lyrics and playback state. Check the port and keep the token out of reports and screenshots. See [Settings and data use](docs/PLAYER_SETTINGS.md#english).
