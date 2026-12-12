# MyNUnit

MyNUnit 是一个正在开发的跨平台 NUnit 测试工具。当前提供命令行 Runner 原型，可以发现和执行 NUnit 3 用例，并输出供未来 GUI 消费的运行事件。桌面界面和 Windows NUnit 2 后端见 [开发计划](DEVELOPMENT_PLAN.md)。

## 构建和运行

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
- `--events` 使用一个新文件。每行是一个 JSON 对象，记录 NUnit XML 或带测试 ID 的 Trace 文本。文件写入后立即刷新。进程 stdout/stderr 可以独立读取。
- 退出码 `0` 表示发现成功或执行没有失败，`1` 表示测试失败，`2` 表示 Runner 出错，`3` 表示没有匹配的用例。

构建后可以用 PowerShell 7 执行 `pwsh -File tests/Verify-Runner.ps1`，验证筛选、参数化用例、Console、Trace 和带源码行号的失败详情。
