# MyNUnit

MyNUnit 是一个正在开发的跨平台 NUnit 测试工具。桌面应用支持现代 .NET 的 NUnit 3 程序集。Windows 上还支持 .NET Framework 4.8 的 NUnit 2.6.4 程序集。[开发计划](DEVELOPMENT_PLAN.md)记录了功能和发布验收项。

## 桌面应用

```powershell
dotnet run --project src/MyNUnit.Desktop
```

点击 **Browse…** 选择测试 DLL，应用会自动发现用例。也可以选择 IPWorks 的 `nsoftware.IPWorks.TestHarness.exe`，应用会加载同目录下的 `nsoftware.IPWorks.Test.dll`。从命令行启动桌面应用时，还可以把构建目录作为参数传入。

顶部播放按钮优先运行当前筛选结果中已勾选的用例。当前筛选结果中没有勾选项时，播放按钮运行全部命中用例。悬停可查看运行范围。运行或发现用例时，同一个按钮切换为停止图标。重跑图标运行上次失败的用例。右键点击测试树中的用例或分组，可以运行该用例或该组中符合当前筛选条件的用例。勾选的命中用例可以通过右键菜单中的 **Run checked matches** 运行。

测试树的分组旁显示当前筛选结果中的用例数。勾选分组可批量选择组内命中的用例，部分选中时显示混合状态。

顶部进度条始终显示本轮全部用例、完成比例和耗时。用例较少时，悬停可查看名称、状态和耗时，点击直接打开详情。用例较多时，每格汇总一段连续的用例，灰色表示尚未运行，失败优先显示红色。点击分组可打开实时热力图，点击失败数可突出显示失败项。热力图中每格对应一个用例，悬停查看信息，点击打开详情。按 Esc 或点击浮窗外部可关闭热力图。

右键点击进度条，勾选 `Show failed tests only` 可只查看失败用例。新失败会按报告顺序加入，完成比例和耗时仍按整轮测试统计。点击 `Failed only ×` 可恢复全部用例。

高级规则支持 `cat`、`test`、`==`、`!=`、`&&`、`||`、`!` 和括号。下面的规则在排除 `Exclude` 的同时，显式保留 `Config`。

```text
((cat == TCPServer || cat == Streams) && cat != Exclude) || cat == Config
```

失败详情顶部的错误栏直接显示错误消息、原始堆栈和测试输出。下方列出带源码位置的调用堆栈。选中一帧可预览本地源码并高亮对应行，C# 文件支持基础语法着色。构建路径和当前机器的目录不同时，用 **Path mapping…** 填写两个源码根目录。预览读取当前机器上的文件，行号来自该次测试的构建产物。

对于能够匹配到最终失败的 IPWorks 或原生错误，详情也会显示错误码和 HRESULT。

应用按程序集自动保存搜索词、Category 的包含与排除、匹配方式、高级规则和勾选的测试。启动时会重新打开最近成功加载的程序集，发现用例后恢复上次的选择。点击运行按钮才会执行测试。**Recent files** 可切换到其他最近打开的程序集并恢复相应的选择。

重新编译已加载的测试程序集后，工具栏下方会显示红色 **Test Assembly changed** 提示。点击 **Reload** 重新发现测试并保留筛选和仍存在的勾选项。加载失败后仍可重试，成功加载后提示消失。运行测试期间会推迟提示，不会自动重新加载或执行测试。

在 **Categories** 中按 **Ctrl+Shift+F** 搜索分类，按 **Esc** 清空搜索。搜索和 **All / Included / Excluded** 标签只改变分类列表，不影响测试范围。点击星标可按程序集收藏置顶，点击 **Tests** 可按整个程序集中的测试数排序。

点击 **+ / −** 包含或排除分类，再点一次取消。**Match** 控制是否需要匹配所有已包含的分类。**Rule…** 中的高级规则优先，点击 **Rule active ×** 返回普通筛选。**Presets** 可以按名称保存和加载包含、排除、匹配方式和高级规则。源码路径映射在点击 **Apply mapping** 后保存。在 Windows 上，这些设置放在 `%LOCALAPPDATA%\MyNUnit\settings.json`。

关闭窗口时会保存窗口大小、最大化状态和三条分隔线的比例，下次启动时恢复。右侧分隔线在测试详情与源码预览之间分配空间。

窗口右下角的 **Theme** 可以选择跟随系统（**System**）、浅色（**Light**）或深色（**Dark**）。主题即时切换并自动保存，默认跟随系统。

底部状态栏显示测试进程使用的 .NET 版本，并约每秒刷新 MyNUnit 界面进程的 CPU 占用率和常驻内存用量。CPU 占用率按可用逻辑处理器的总容量计算，内存以 MiB 显示。

点击顶部工具栏的 **Export last run** 下载图标，可导出最近一次运行的 NUnit 结果 XML 或完整的 Console / Trace 日志。导出范围包括该轮全部用例，不受当前选中项或进度条筛选影响。停止运行后，已收到的日志仍可导出。有最终报告时才会启用 XML 导出。

**Run output** 和单个测试详情中的日志列表保留全部输出，只绘制可见行。支持 Ctrl 或 Shift 多选、Ctrl+A 全选、Ctrl+C 复制，右键菜单可直接复制全部内容。超长行会分段显示，复制连续行时保留原始换行。大日志使用临时文件缓存，新一轮运行开始或关闭窗口时自动清理上一轮的临时文件。手动导出的文件不受影响。

## 命令行 Runner

使用 .NET 10 SDK 或更高版本构建。Runner 目标为 `net6.0`，以便在 .NET 6 进程中运行现有 IPWorks 测试。如果机器没有 .NET 6，Runner 可以使用已安装的更高主版本。测试程序集和依赖仍须与所选运行时兼容。执行明确面向更高运行时的测试时，可以用 `dotnet exec --runtimeconfig <目标运行时配置> <Runner DLL> ...` 指定运行时。

```powershell
dotnet build MyNUnit.sln
$runner = 'src/MyNUnit.Runner/bin/Debug/net6.0/MyNUnit.Runner.dll'
$assembly = 'tests/MyNUnit.SampleTests/bin/Debug/net6.0/MyNUnit.SampleTests.dll'
dotnet $runner discover $assembly --events discovery.jsonl
dotnet $runner run $assembly --include Network --exclude Quarantined --events run.jsonl
```

用 IPWorks 时，将程序集路径换成对应输出目录下的 `nsoftware.IPWorks.Test.dll`。把 `nunit.framework.dll` 和构建依赖保留在该目录。Runner 使用该目录作为测试工作目录。

- `--include` 和 `--exclude` 可重复。包含默认匹配任一，`--match-all` 要求匹配全部包含类别，排除优先。
- `--test` 可重复，使用发现结果中的完整用例名。所选名称仍受 Category 规则约束。
- `--test-list` 接受包含完整用例名的 JSON 数组文件，适用于长名单。
- `--events` 使用一个新文件。每行是一个 JSON 对象，记录 NUnit XML 或带测试 ID 的 Trace 文本。文件写入后立即刷新。进程 stdout/stderr 可以独立读取。
- 退出码 `0` 表示发现成功或执行没有失败，`1` 表示测试失败，`2` 表示 Runner 出错，`3` 表示没有匹配的用例。

构建后可以用 PowerShell 7 执行 `pwsh -File tests/Verify-Runner.ps1`，验证筛选、参数化用例、Console、Trace 和带源码行号的失败详情。

Windows 上的 NUnit 2 命令行 Runner 位于 `src/MyNUnit.LegacyRunner/bin/Debug/net48/MyNUnit.LegacyRunner.exe`，可以直接执行，参数与现代 Runner 相同。运行 `pwsh -File tests/Verify-LegacyRunner.ps1` 可验证 NUnit 2 的分类、Console、Trace 和结构化错误码。

## 发布构建

```powershell
dotnet publish src/MyNUnit.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/release-win-x64
dotnet publish src/MyNUnit.Desktop -c Release -r osx-arm64 --no-self-contained -o artifacts/release-osx-arm64
```

两个发布目录均需要 .NET 10 运行时来启动 GUI，测试进程使用测试产物所需的运行时。在 Windows 发布目录中打开 `MyNUnit.Desktop.exe`。在 macOS 发布目录中，从终端执行 `dotnet MyNUnit.Desktop.dll`。

## 自动验收

[GitHub Actions 工作流](.github/workflows/verify.yml)发布 Windows x64 构建，并用发布目录中的两个 Runner 执行项目自带的样例测试。无窗口桌面检查会加载实际 Avalonia 界面，覆盖程序集加载失败、筛选、取消后重新运行、失败重跑和源码详情。通过后会上传 Windows 构建产物。macOS 实机验收安排在 Windows 稳定性验收之后。

本地复现桌面检查时，先构建样例程序集和 `tests/MyNUnit.DesktopSmoke`，再执行 `pwsh -File tests/Verify-Desktop.ps1 -PublishDirectory artifacts/release-win-x64`。在 Mac 上使用 `artifacts/release-osx-arm64`，只需构建现代 .NET 样例。
