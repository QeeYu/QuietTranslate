# 轻译 QuietTranslate

Windows 翻译工具。选中文字就能翻译，也可以框选图片识别文字，或打开输入栏翻译自己写的话。

[下载 Windows x64 版](https://github.com/QeeYu/QuietTranslate/releases/latest)

1. 安装 **.NET 8 Desktop Runtime x64**。支持 Windows 10 2004 及以上版本。
2. 解压发布包到固定文件夹，运行 `QuietTranslate.exe`。
3. 在「翻译服务」选好服务，按平台要求填写密钥和模型。测试成功后点「保存并应用」。
4. 如需自动启动，在「常规 → 开机启动」勾选「登录 Windows 后自动启动」，再点「应用启动设置」。登录后轻译在托盘运行。

| 操作 | 默认方式 |
| --- | --- |
| 划词翻译 | 选中文字，点击「译」或按 **Ctrl+Alt+Q** |
| 截图翻译 | **Ctrl+Alt+W**，框选图片里的文字 |
| 输入翻译 | **Alt+T** 开关输入栏，停顿后自动翻译，**Ctrl+Enter** 立即翻译 |
| 暂停 / 恢复 | **Pause**，也可使用系统托盘菜单 |

设置按任务归类。「常规」管理开机启动和主题，「翻译服务」管理平台和密钥，「截图识别」管理 OCR，「划词与快捷键」管理输入触发方式。

快捷键可改。某个组合被占用时，设置会显示实际分配的按键。通用 AI 可在「翻译服务」所选模型下开启孤词释义。「气泡与按钮」可以预览并调整外观。「应用规则」可为游戏设置自动暂停，也可以为特定应用指定源语言。

![划词翻译演示](docs/images/selection-demo.gif)

![输入翻译演示](docs/images/manual-demo.gif)

## 数据与隐私

普通翻译、AI 翻译和云端 OCR 使用你选择的服务。云端 OCR 会接收框选图片，翻译服务会接收待译文字。Windows 本地 OCR 在电脑上识图。轻译不保存原文、截图或译文历史。API 密钥存入当前用户的 Windows 凭据管理器，设置保存在 `%LOCALAPPDATA%\QuietTranslate.Public`。

公开版使用独立配置，第一次运行时需要选择服务并填写凭据。退出轻译请使用托盘菜单。移动程序后，重新应用启动设置即可更新启动路径。

## 构建

使用 Windows 和 .NET 8 SDK。在根目录执行 `dotnet build -c Release`。运行 `python tools/package.py` 可生成 Windows x64 下载包及 SHA-256 校验值。若需要独立的本机 OCR 接口，见[本机 OCR 教程](local-ocr/本机OCR教程.md)。
