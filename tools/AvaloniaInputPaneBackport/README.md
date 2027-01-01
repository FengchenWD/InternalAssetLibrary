# Avalonia 11.3.7 输入面板生命周期回移

来源：AvaloniaUI/Avalonia `c0183eaa88c16ba10890407ab143413006d312fb`。`upstream`保留11.3.7原始源码、等价两处补丁、上游完整差异和MIT许可证；`WindowsInputPane.patched.cs.txt`是回移后的可审阅源码。

实际Crash Dump经DbgEng/SOS展开：真实第二次Close → WindowImpl.Dispose → WindowsInputPane.Dispose → COM Unadvise；已发布DLL的IL确认Unadvise前清空_windowImpl且OnStateChanged无disposed检查。该COM重入/晚到回调缺陷与上游修复一致，不是仅凭最近导出符号推断。正常退出仍须用无StartupHook的真实Windows路径验收。

## 构建

客户端csproj导入同目录targets；正常`dotnet build`/`dotnet publish`自动运行此构建工具。需要.NET10 SDK和NuGet恢复Mono.Cecil **0.11.6**，只用于构建，不进入客户端运行依赖；客户端所有原依赖版本保持不变。受限离线环境可先将官方mono.cecil.0.11.6.nupkg放到本地feed，然后`dotnet restore tools/AvaloniaInputPaneBackport/AvaloniaInputPaneBackport.csproj --source <feed>`。工具不运行外部代码，不联网下载，不修改NuGet缓存。

这是一份可复现的**构建时IL回移**：输入整份官方11.3.7 DLL，只允许已审阅SHA；保留原程序集引用、类型和其他方法体。将Dispose中的置空移至解除订阅/释放之后，并在OnStateChanged入口增加disposed返回。写入后逐方法核对语义，仅这两处允许变化，其他3034个方法体保持一致。未知输入或结构不一致直接失败，不发布未经修复的替代结果。

输出位于客户端intermediate的`avalonia-inputpane-backport/`，以新MVID/确定性时间戳生成。targets将本地副本用于编译、复制及单文件发布；`AVALONIA_INPUT_PANE_BACKPORT.json`同时发布，记录原/补丁SHA、MVID、程序集版本、源提交和方法检查。不得手工覆盖发布目录掩盖未走此构建流程的产物。

原程序集名称/版本/公钥绑定身份保留；修改过的程序集**不声称具有官方原始强名称加密签名**（写出时清除StrongNameSigned标记）。这不是正式客户端更新签名或更新源变更。此本地.NET客户端加载与实际窗口行为仍需通过发布EXE验证。补丁身份必须以清单SHA和源码为准，不把它冒充未经修改的官方DLL。

## 回退及维护

所有输入字节、历史交付不变。可恢复已验收历史包，或撤回客户端csproj的这一项Import后重建（会恢复已知上游关闭缺陷，不作为本轮修复版本）。未来若升级含官方修复的版本，应显式评估后移除此回移；SHA保护会阻止它悄悄作用于新版本。不存在运行时补丁钩子，也不吞掉原生异常。
