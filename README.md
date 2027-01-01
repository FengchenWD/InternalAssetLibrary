<div align="center">

<img src="src/InternalAssetLibrary.Client/Assets/internal-asset-library-rounded-128.png" width="80" alt="汀五素材管理器图标">

# 汀五素材管理器

**在剪辑软件旁边，给音效、配乐和镜头留一个随手能搜的窗口。**

Windows x64　·　v3.0.0　·　本地可独立使用

[下载客户端安装包](https://github.com/FengchenWD/InternalAssetLibrary/releases)　 /　 [更新日志](CHANGELOG.md)　 /　 [云端服务搭建指南](src/InternalAssetLibrary.Server/README.md)

</div>

## 给这次转场找一声列车

时间线刚好切到站台。你记得存过一段列车从远处开来的声音，却想不起放在哪块硬盘。

按 <kbd>Ctrl</kbd> + <kbd>F2</kbd>，搜「列车」。选中一条录音，点波形中间直接听车经过的那一刻。声音合适，就把文件拖进剪辑软件。

![条形视图示意，左边是音效目录，右边四段录音各有一条可定位的波形，当前正在试听列车驶过](docs/images/library.svg)

*界面示意，使用虚构素材名。第一次使用时，在「我的素材」里添加你常用的文件夹即可。*

### 音效看波形，镜头看画面

- **挑配乐**　切到条形，横向拉宽窗口，波形也跟着变长。可以悬停试听，也可以选中后按空格播放或暂停。
- **找空镜**　切到方格，把视频和图片铺开看。想找昨天刚改过的图，就按文件修改时间排序。
- **整理硬盘**　给常用素材加标签，批量改名。移动硬盘暂时离线时，已收录的目录和标签可以保留。

### 只想要火车经过的 7 秒？

打开编辑模式，播放到第 5 秒按 <kbd>I</kbd>，第 12 秒按 <kbd>O</kbd>。试听选中的范围，调好音量，按 <kbd>Ctrl</kbd> + <kbd>E</kbd> 导出片段。原录音留着，下次还可以取另一段。

![截取范围示意，18 秒录音中第 5 到第 12 秒高亮显示](docs/images/trim.svg)

## 和搭档用同一套素材

一个人剪片，添加本地文件夹就够了。团队有自己的素材库服务时，填入服务地址并登录，就能在同一个窗口里找本机和团队的素材。

| 你想做什么 | 在哪里操作 |
| --- | --- |
| 把整套音效交给搭档 | 打开「云端素材」，选好目录，点「上传文件夹」。单个素材用旁边的「上传文件」。 |
| 先听几条，只取合适的 | 先试听云端预览。需要原件时再下载，显示「可拖出」后就可以拖到剪辑软件里。 |
| 把同一套调色方案交给团队 | 在 LUT 库中管理本地 `.cube` 文件，或选用团队共享的 LUT。 |
| 找回误删的素材 | 到「传输与回收站」查看仍在保留期内的项目，按权限恢复。 |

管理员可以在浏览器中打开 `/admin`，分配成员权限、检查缺少原件或预览的素材，并重试生成缩略图。

## 装好后，记住这几个键

从 [Releases](https://github.com/FengchenWD/InternalAssetLibrary/releases) 选择已发布的 Windows x64 安装包。升级时先暂停传输、退出旧版，再沿用原目录安装。页面上的版本号是源码版本，安装包以 Releases 实际附件为准。

| 呼出主界面 | 呼出搜索窗口 | 软件内搜索 | 试听 / 暂停 |
| :---: | :---: | :---: | :---: |
| <kbd>Ctrl</kbd> + <kbd>F1</kbd> | <kbd>Ctrl</kbd> + <kbd>F2</kbd> | <kbd>Ctrl</kbd> + <kbd>K</kbd> | <kbd>Space</kbd> |

前两个快捷键在汀五运行时全局生效。和剪辑软件冲突时，在「设置 → 快捷键设置」中更换或停用。

<details>
<summary><b>给准备自行构建或搭建服务的朋友</b></summary>

使用 [global.json](global.json) 指定的 .NET 10 SDK，在仓库根目录运行 `dotnet build InternalAssetLibrary.slnx -c Release`。Windows 构建会自动应用 [输入面板修复](tools/AvaloniaInputPaneBackport/README.md)。

- [素材库服务与管理后台](src/InternalAssetLibrary.Server/README.md) · [配置样例](deployment/.env.example)
- [媒体组件准备](docs/MEDIA_RUNTIME.md) · 旧教程中的版本参数对应历史版本，本版使用 `pwsh -File scripts/publish-client.ps1 -Version 3.0.0`。

</details>

<details>
<summary><b>作者与使用许可</b></summary>

风尘WD（FengchenWD）开发，使用 AI 辅助编程和整理文档。**用汀五制作的视频无需给软件作者署名。** 请确认你有权使用和分享所选素材。

自研代码适用 [GPL-3.0-only](LICENSES/GPL-3.0-only.txt)，并按第 7(b) 条[保留合理的原作者署名](LICENSES/AUTHOR_ATTRIBUTION.md)。作者有权授权的文档和美术资源适用 [CC BY-NC-SA 4.0](LICENSES/CC-BY-NC-SA-4.0.txt)。各类材料分别授权，第三方组件沿用各自许可。详见[授权范围](LICENSES/README.md)及[第三方声明](THIRD_PARTY_NOTICES.md)。

</details>
