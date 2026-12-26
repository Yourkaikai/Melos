# 首页素材

首页默认使用「暮色港湾」。保留 `?scene=lake` 切回代码版，远山与水面由 `src/motion/lake.ts` 在浏览器中绘制。

## 实拍背景

每次只加载选中的一组实拍，路径均相对于站点根目录。原片和首帧遵循 [Pexels 许可](https://www.pexels.com/license/)。素材的使用范围以该许可为准。站点使用经过调色、裁切和循环剪辑的无声版本。

| 预览 | 文件名 | 作者和原片 | 时长 |
| --- | --- | --- | --- |
| 默认或 `?scene=harbor` | `public/assets/scenes/harbor.mp4` 和同名 JPG | [Optical Chemist · 暮色港湾](https://www.pexels.com/video/moody-lake-view-with-boats-and-mountains-31856352/) | 9.875 秒 |
| `?scene=dawn` | `public/assets/scenes/dawn.mp4` 和同名 JPG | [Connor Scott McManus · 朝霞云海](https://www.pexels.com/video/a-sunrise-over-a-lake-with-fog-and-clouds-18840250/) | 8.3 秒 |
| `?scene=mist` | `public/assets/scenes/mist.mp4` 和同名 JPG | [AP Vibes · 晨雾中的湖与远山](https://www.pexels.com/video/a-lake-with-fog-and-mountains-in-the-distance-27671881/) | 6.9 秒 |
| `?scene=alpine` | `public/assets/scenes/alpine.mp4` 和同名 JPG | [Joshua Woroniecki · 加拿大梦莲湖日出](https://www.pexels.com/video/perfect-mountain-lake-reflection-at-sunrise-moraine-lake-banff-20625752/) | 13 秒 |

浏览器先显示同构图首帧。开启系统减少动态效果或已暂停背景时，首次进入页面只加载首帧。视频播放与试听音频相互独立。

## 任务栏胶囊

`public/assets/capsules/` 中的图集来自 Melos V2.0.21 的 WPF 控件 `TaskBarMediaControl`。使用浅色磨砂、频谱、静态进度条和媒体按钮，按 3 倍分辨率导出。封面取自站点现有试听素材。调整胶囊时应一并更新各曲目与语言的图集，并核对 `MelosCapsule.tsx` 的裁切位置与交互区域。

## 播放器识别图标

`public/assets/players/` 中的图标用于标识相应播放器，图标和商标归各自权利人所有。文件按以下顺序对应站内双语列表。调整顺序时同步更新 `playerIcons` 与两种语言的名称、说明。

- [QQ 音乐](https://y.qq.com/) 的[原始图标](https://y.qq.com/favicon.ico?max_age=2592000)
- [网易云音乐](https://music.163.com/) 的[原始图标](https://s1.music.126.net/style/favicon.ico?v20180823)
- [Spotify](https://open.spotify.com/) 的[原始图标](https://open.spotifycdn.com/cdn/images/favicon32.b64ecc03.png)
- [Apple Music](https://music.apple.com/) 的[原始图标](https://music.apple.com/assets/favicon/favicon-180.png?v=2)
- [iTunes](https://www.apple.com/itunes/) 的[原始图标](https://www.apple.com/v/itunes/home/l/images/overview/itunes_logo__dwjkvx332d0m_small_2x.png)
- [酷狗音乐](https://www.kugou.com/) 的[原始图标](https://www.kugou.com/root/favicon.ico)
- [汽水音乐](https://www.douyin.com/qishui/) 的[原始图标](https://lf-luna.qishui.com/obj/music-luna-fe/luna/home/1.0.0.310/favicon.png)
- [YouTube Music](https://music.youtube.com/) 的[原始图标](https://music.youtube.com/img/favicon_96.png)
- [洛雪音乐](https://lxmusic.toside.cn/) 的[原始图标](https://lxmusic.toside.cn/img/favicon.ico)
- [AIMP](https://www.aimp.ru/) 的[原始图标](https://www.aimp.ru/v2/theme/images/tile120.png)
- [foobar2000](https://www.foobar2000.org/) 的[原始图标](https://www.foobar2000.org/favicon.ico)
