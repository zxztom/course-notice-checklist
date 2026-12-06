# 课讯清单

<img src="src/web/icon.png" alt="课讯清单的绿色勾选图标" width="96" height="96">

Windows 本地应用。从指定的微信群和学习通收件箱收录消息，再由用户配置的 Chat Completions 接口整理成可勾选清单。分享构建与原先的个人收件箱使用不同的数据目录和本地端口。

## 使用

从 [发布页](../../releases/latest) 下载 Windows x64 压缩包。解压整个文件夹，再运行「课讯清单.exe」。

在「设置」里添加微信群或连接学习通，再填写自己的 API 地址、模型 ID 和密钥。华师大同学可点「选用华师大 ChatECNU」，粘贴本人的个人令牌。测试连接通过后，可以开启每小时整理。更多步骤见压缩包内的「使用说明.txt」。[ChatECNU API 文档](https://developer.ecnu.edu.cn/vitepress/llm/index.html)

首页按时间和变更状态显示待办。勾选时可以立即撤销，也可以到「已完成 · 可恢复」恢复。电脑弹窗根据已知日期和时刻安排，支持试弹和关闭。更新时先退出旧版后台，新版会沿用这个 Windows 用户的原有数据。

## 构建

在 Windows PowerShell 依次运行 `src/launcher/build.ps1`、`src/capture/build.ps1`、`src/toasts/build.ps1` 和 `src/study/build.ps1`。捕获与通知组件需要 Windows SDK 的引用程序集。学习通构建脚本会按需获取 WebView2 依赖。项目已附上图标资源，改图后可运行 `tools/build-icon.ps1` 重新生成。

从 Python 官方下载 [3.14.10 Windows x64 embeddable package](https://www.python.org/downloads/release/python-31410/)，保存为 `work/python-embed.zip`。运行 `python -B package_release.py work/course-notice-checklist-v0.3.2-windows-x64.zip`，打包器会核对运行库哈希并只纳入明确列出的程序文件。接口请求使用 [Chat Completions API](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)。
