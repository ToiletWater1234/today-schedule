# 今日日程

「今日日程」是 Windows 桌面小组件，用来查看本地 XLSX 复习计划、临时日程和学习通待提交作业。双击桌面上的 `TodaySchedule` 快捷方式，或直接打开 `TodaySchedule.exe`。

## 日程与系统托盘

- 「今日日程」显示当前复习日。Windows 本地时间每天 04:00 换日，00:00–03:59 仍显示前一天。
- 首页顶部的「历史日程」显示未完成数。点击展开后可查看每项过期任务及其原日期。将任务标记为完成后，它会从历史列表移出。休息、考试等无需打卡的安排不会积压在历史列表中。
- 展开后可勾选当日任务、导入工作簿、新建模板、添加单日临时事项或管理日程。XLSX 勾选写回原表，临时事项在本地保留 10 天。工作表字段见 [XLSX 导入规范](xlsx-import-spec.md)。
- 标题栏「−」会把窗口收到 Windows 系统托盘。单击托盘图标，或再次打开桌面快捷方式，即可恢复窗口。右键托盘图标可以退出。
- 展开后可开启或取消自启动。开启后，小组件会在当前用户登录 Windows 时打开。

## 学习通作业

首次打开「作业」时，在学习通官方页面登录。小组件显示待提交作业，并按截止时间从早到晚排序。作业更新为已提交或已完成后，会在刷新时移出列表。点击作业卡片可打开学习通原页面。

### 自动生成答案解析

1. 点「作业」→「展开」→「设置」。
2. 选择 **OpenAI GPT**、**DeepSeek** 或 **通义千问**，粘贴该服务商的 API 密钥。软件自动填写官方接口和模型。其他 OpenAI 兼容服务可以选择「自定义兼容接口」，再填写地址和模型。
3. 保持「自动生成解析」开启并保存。学习通登录有效时，剩余时间大于零且不超过 **24 小时**的待提交作业会自动检查。窗口收到系统托盘后仍会检查。
4. 生成后点作业旁的「查看解析 PDF」。作业提交后，PDF 仍可通过设置里的「打开解析文件夹」查看。

需要提前学习时，点待提交作业卡片下方的「手动生成解析」。已配置模型即可使用，即使关闭自动生成或作业距离截止还有 24 小时以上。生成后，按钮会改为「查看解析 PDF」。

PDF 先列网页原题、选项及可读的题图，遇到只有附件中才有的题目时补上附件摘录；后半部分按题号列出答案和完整步骤，覆盖选做、选填及各小问。模型会将正文与附件一同判断，只为含具体题目的作业生成 PDF。纯展示、上传成果或阅读类作业可以跳过。解析仅供学习与核对，作答和提交由你在学习通完成。

每项作业的结果按学习通作业标识保存在本地。成功生成后，刷新或重启会复用结果。导出 PDF 失败时可以用已取得的答案重新导出。模型请求失败后，界面会提示原因，手动重试会发起新请求，可能再次计费。

### 题目和附件

- 小组件会尝试读取学习通当前账号可见的题目、选项、图片与附件。如果题目需要先手动进入答题页，请从卡片打开作业。对于预览页、只有图片的题目或无法直接下载的附件，可用卡片旁的「添加题目附件」提供截图或本地文件。
- GPT 和 DeepSeek 预设支持常见图片、PDF、Word、PowerPoint、Excel 和纯文本。通义千问预设接受文本与图片。文档可以转成图片后添加；自定义接口需选择支持相应文件类型的模型。
- 单项作业附件总大小上限为 24 MB，单个纯文本附件上限为 256 KB。手动选择的附件用于替代该次解析的自动下载附件。
- 所选服务商会收到题目、附件和生成提示词。学习通登录会话留在 WebView2，密钥由 Windows DPAPI 加密保存在当前用户目录。模型请求按服务商规则计费。DeepSeek 文档会使用其文件解析接口，并设置文件过期时间。

## 文件位置

| 内容 | 位置 |
| --- | --- |
| 程序、图标和空白模板 | `TodaySchedule.exe`、`TodaySchedule.ico`、`schedule-template.xlsx` |
| 导入列表和临时日程 | `%LOCALAPPDATA%\TodaySchedule\imports.txt` 和 `temporary-schedule.xml` |
| 学习通浏览器会话、解析设置和本地记录 | `%LOCALAPPDATA%\TodaySchedule` |
| 解析 PDF | `%LOCALAPPDATA%\TodaySchedule\作业解析` |

运行需要 Windows、.NET Framework 4.8 或兼容版本和 Microsoft Edge WebView2 Runtime。XLSX 勾选写回使用桌面版 Microsoft Excel。移动程序时，请将同目录的 WebView2 DLL 一起保留。首次使用时，可通过「导入 XLSX」添加自己的工作簿，或用「新建模板」生成空白工作簿。

## 开发

源代码用 C# 和 WPF 编写。`Widget.cs` 负责托盘、标签和日程界面，`ReviewPlan.cs` 负责 XLSX 与临时日程，`Homework.cs` 和 `Read*.js` 读取学习通，`StudySolutions.cs` 与 `WidgetStudy.cs` 负责模型配置、解析和 PDF。

在本目录运行下列 PowerShell 命令可以重新编译 64 位程序。编译前请从桌面或托盘退出小组件。

```powershell
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$assemblies = @(
    'System.Xaml.dll', 'System.Xml.Linq.dll', 'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll', 'System.Web.Extensions.dll', 'System.Web.dll',
    'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Net.Http.dll',
    'System.Security.dll', 'Microsoft.CSharp.dll', 'Microsoft.VisualBasic.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll',
    'WPF\UIAutomationTypes.dll'
)
$references = $assemblies | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
& (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    '/out:TodaySchedule.exe' '/win32icon:TodaySchedule.ico' @references `
    '/reference:Microsoft.Web.WebView2.Core.dll' '/reference:Microsoft.Web.WebView2.Wpf.dll' `
    '/resource:TodaySchedule.ico,ReviewWidget.Icon.ico' '/resource:schedule-template.xlsx,ReviewWidget.Template.xlsx' `
    '/resource:ReadHomework.js,ReviewWidget.ReadHomework.js' '/resource:ReadQuestions.js,ReviewWidget.ReadQuestions.js' `
    Widget.cs ReviewPlan.cs Homework.cs StartupShortcut.cs StudySolutions.cs WidgetStudy.cs
```

[OpenAI 文件输入文档](https://developers.openai.com/api/docs/guides/file-inputs) · [DeepSeek 文件解析文档](https://api-docs.deepseek.com/guides/document_parsing/) · [通义兼容接口文档](https://www.alibabacloud.com/help/en/model-studio/compatibility-of-openai-with-dashscope)
