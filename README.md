# 今日日程 · 插件开发

今日日程是 Windows WPF 桌面小组件。核心标签固定提供日程，插件提供栏目、操作和日程条目。

Windows x64 压缩包可在 [GitHub Releases](https://github.com/ToiletWater1234/today-schedule/releases/tag/v1.1) 下载。解压整个目录后打开 `TodaySchedule.exe`。

## v1.1 主题、作业入口和比赛列表

- 齿轮设置新增「主题与配色」，提供四套预设和调色盘。普通黑灰文字与白色卡片底色固定，窗口不透明度可在 35%–100% 之间调节。保存后重启仍生效。
- 点击学习通作业卡片或「去提交」，已开始的普通作业会优先打开官方答题页。未开始或限时作业仍会打开学习通原入口。
- XCPC 默认显示未来七天内最早开赛的一场，其余比赛可按开赛时间展开查看。

## v1.0.3 学习通登录兼容性修复

- 支持学校统一认证的 HTTPS 跳转。登录验证弹窗保留与原窗口的关联。
- 新增「登录完成，刷新作业」，确认登录会话能读取作业后再关闭登录窗口。
- 缺少 WebView2 Runtime 时，显示所需组件的提示。

## v1.0.2 学习通附件解析修复

- 修复学习通作业的文档附件在调用 DeepSeek 生成答案时引用格式错误、导致 HTTP 400 的问题。
- 区分附件上传、附件引用和模型认证错误。大模型设置增加 DeepSeek「测试连接」，用于检查密钥。

## v1.0.1 Bug 修复与功能更新

- 修复 XCPC 在未导入刷题计划时跳过提交同步的问题。QOJ 登录后可识别并绑定当前账号，也能识别站点的 `AC ✓` 通过标记。
- 新增 QOJ、洛谷和牛客的账号绑定与公开赛历支持。各平台的个人提交和公开赛历状态分别显示在「绑定OJ」的对应账号下方。
- 调整展开与收起按钮的方向。展开箭头朝外，收起箭头朝内。

## 插件入口

| 内容 | 文档 |
| --- | --- |
| 开发独立 JSON / HTTPS 插件 | [JSON 插件规范与示例](plugins/json/README.md) |
| 学习通作业插件 | [使用与日程联动](plugins/chaoxing/README.md) |
| XCPC 插件 | [绑定 OJ、刷题计划规范与模板](plugins/xcpc/README.md) |
| 核心日程的工作簿格式 | [XLSX 导入规范](xlsx-import-spec.md) |

将新插件放入 `plugins/<id>/`，目录内包含实现、使用说明，以及该插件需要的模板和示例。文档应写明数据来源、栏目操作、与今日日程的交互规则和日程日期的定义。独立插件使用 JSON 定义和 HTTPS 数据源接口，无需重新编译。

## 日程接口

内置插件通过 `PluginScheduleContribution` 提供稳定渲染键 `Key`、历史标志 `Historical` 和卡片工厂 `Card`。插件决定何时发布、更新和撤回条目。宿主统一渲染、管理可见性，并将历史条目收入历史日程。行内链接和操作由插件处理。新增内置插件时，在插件注册表登记唯一 ID，在栏目切换处接入该插件的呈现与操作。

大模型是宿主服务。熟悉 `StudySolutions.RequestConversationAsync` 后，插件可提交任务专用指令和对话，由宿主复用已配置的模型；密钥留在宿主中。插件首次处理未知数据时应缓存模型结果，重复同步不应自动重复计费。

## 构建插件和宿主

需要 Windows、.NET Framework 4.8 和 Microsoft Edge WebView2 Runtime。将 [WebView2 SDK 1.0.4370.26](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26) 的 `lib/net462` 下两个 WebView2 DLL，以及 `runtimes/win-x64/native/WebView2Loader.dll` 放在仓库根目录。随后在 PowerShell 运行 `.\build.ps1`。用 Excel 写回勾选状态需要桌面版 Microsoft Excel。

本地配置、同步记录、模型密钥和用户导入的资料存于 `%LOCALAPPDATA%\TodaySchedule`，开发时可用独立测试目录和样例账号。
