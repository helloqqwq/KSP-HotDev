# KSP-HotDev

给 Kerbal Space Program 1.12.x 用的**热重载开发框架**：稳定加载器 + 可热替换 Payload + TCP 控制端口 + PowerShell CLI。

- 加载器 DLL 只加载一次，开发中只替换 Payload DLL，**不用重启 KSP**。
- 自动监听 Payload 文件变化并热重载；新 Payload 编译/加载失败时自动回滚到上一版。
- Harmony 补丁按 generation 隔离与清理，连续重载不会叠加或丢失补丁。
- 内置 `HotDevScenario` 存档持久化，Payload 可通过 `HotPayloadContext` 读写当前存档数据。
- 提供 `ksphot` CLI：安装加载器、编译/热替换示例 Payload、监听源码、发送游戏内命令、查看状态。
- 附带最小示例 Payload（`KspHotDev.SamplePayload`），可作为开发新 Payload 的模板。

> 地形碰撞/破坏模组是独立仓库：[KSP-TerrainDestruction](https://github.com/helloqqwq/KSP-TerrainDestruction)。它作为本框架的一个 Payload 运行。

## 仓库结构

```text
src/KspHotDev.Loader/        稳定加载器
  HotLoader.cs               KSPAddon 入口、程序集热加载/卸载、自动重载、Harmony 清理、状态窗口
  ControlServer.cs           127.0.0.1:31080 命令服务
  HotPayload.cs             IHotPayload / IHotScenarioListener / HotPayloadContext 契约
  HotDevScenario.cs         存档 ScenarioModule（FLIGHT / SPACECENTER / TRACKSTATION）
  HotScenarioStore.cs       当前存档 ConfigNode 存储
  KspHotDev.Loader.csproj
src/KspHotDev.SamplePayload/ 最小示例 Payload（命令、Harmony 探针、存档计数）
tests/KspHotDev.BadPayload/  用于验证失败回滚的测试 Payload
ksphot.ps1 / ksphot.cmd      PowerShell CLI
Directory.Build.props        KSP 路径与目标框架配置
ksp-hot-dev.local.props.example  本地路径配置模板
```

## 环境要求

- Windows x64，KSP 1.12.5（`KSP_x64.exe`）
- Harmony（`GameData/000_Harmony/0Harmony.dll`）
- .NET SDK（工程目标框架 `net472`，NuGet 引用 `Microsoft.NETFramework.ReferenceAssemblies`）
- PowerShell 5+

## 快速开始

1. 配置本地 KSP 路径（该文件已被 `.gitignore` 忽略）：

```powershell
Copy-Item ksp-hot-dev.local.props.example ksp-hot-dev.local.props
# 编辑 ksp-hot-dev.local.props，把 <KspDir> 改成自己的 KSP 目录
```

2. 编译加载器和示例 Payload，并安装到游戏：

```powershell
.\ksphot.cmd install
```

会安装：

```text
GameData\KspHotDev\Plugins\KspHotDev.Loader.dll
GameData\KspHotDev\hotdev.cfg
```

3. 启动 KSP 到主菜单，检查连接与 Harmony 探针：

```powershell
.\ksphot.cmd status
.\ksphot.cmd probe        # 预期: OK base|patched
.\ksphot.cmd cmd sample.ping
.\ksphot.cmd cmd sample.bump
```

4. 修改 `src\KspHotDev.SamplePayload\SamplePayload.cs` 后热重载：

```powershell
.\ksphot.cmd build        # 编译并原子替换 Payload DLL，游戏内自动重载
.\ksphot.cmd watch        # 或监听源码，保存即编译
```

> 修改 `KspHotDev.Loader` 本身后需要重启一次 KSP。

## CLI 命令

```text
ksphot install                  编译并安装稳定加载器，写入热载荷配置
ksphot build                    编译示例 Payload 并复制到 hot/（游戏内自动热重载）
ksphot watch                    监听 Payload 源码，保存即编译
ksphot ping                     测试游戏内控制端口
ksphot status                   查看 generation、程序集版本、错误、可用命令
ksphot probe                    测试 Harmony 补丁清理（预期: OK base|patched）
ksphot reload [dll路径]         立即重载当前载荷
ksphot unload                   卸载当前载荷，移除 Harmony 补丁
ksphot cmd <name> [args...]     调用 Payload 注册的命令
ksphot overlay [on|off]         显示/隐藏游戏内状态窗口
ksphot autoreload [on|off]      开关文件变化自动重载
ksphot help                     帮助
```

直接通过 TCP 调用控制端口时，协议为每行一条命令：`CMD <name> [args...]`、`PING`、`STATUS`、`RELOAD` 等，响应一行文本。

## Payload 开发约定

Payload 程序集引用 `KspHotDev.Loader.dll`，并至少实现一个 `IHotPayload` 类型：

```csharp
using KspHotDev;

public sealed class MyPayload : IHotPayload
{
    public void Initialize(HotPayloadContext context)
    {
        context.RegisterCommand("my.ping", args => "pong " + context.Generation);
        context.Log("my payload ready");
        // 需要 Harmony 时，用 context.HarmonyId 创建 Harmony 实例并在 Shutdown 里 UnpatchAll
    }
    public void Shutdown() { }
    public void OnUpdate() { }
    public void OnFixedUpdate() { }
    public void OnGui() { }
}
```

- `HotPayloadContext` 提供 `Generation`、`HarmonyId`、`GameRoot`、`PayloadPath`、`RegisterCommand`、`Log`、`ScenarioRevision`、`LoadScenarioData` / `SaveScenarioData` / `ClearScenarioData`。
- 实现 `IHotScenarioListener` 可在 KSP 读档后收到 `OnScenarioLoaded()` 回调。
- 参考实现：`src/KspHotDev.SamplePayload/SamplePayload.cs`。

### 接入自定义 Payload 工程

`ksphot.ps1` 顶部变量默认指向 `src\KspHotDev.SamplePayload`。开发自己的 Payload 时可以：

- 直接替换/修改 `SamplePayload` 工程与源码；或
- 修改 `ksphot.ps1` 中的 `$PayloadProject`、`$HotDll`、`$HotPdb`、`Get-PayloadSourceSignature` 里的源码目录；或
- 不修改 `ksphot.ps1`，只把编译好的 DLL 复制到 `GameData\KspHotDev\hot\`，并确保 `hotdev.cfg` 中 `payload=` 指向该文件。

`hotdev.cfg` 示例：

```text
port=31080
payload=C:\...\GameData\KspHotDev\hot\KspHotDev.SamplePayload.dll
autoReload=true
showOverlay=true
```

## 配置

本地构建路径由 `ksp-hot-dev.local.props` 提供：

```xml
<Project>
  <PropertyGroup>
    <KspDir>C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program</KspDir>
  </PropertyGroup>
</Project>
```

`Directory.Build.props` 也支持环境变量 `KSP_DIR`。

## 许可证

本项目采用 **MIT Non-Commercial License（MIT-NC）**，见 [LICENSE](LICENSE)。

- 允许个人、教育、研究等**非商业用途**下的使用、复制、修改、合并、发布、分发与再许可；
- **禁止任何直接或间接的商业用途**；商业使用需事先取得版权持有人的书面许可；
- 需保留版权声明与许可声明，软件按“原样”提供、不附带任何担保。

注意：由于包含非商业限制，MIT-NC 不属于 OSI 定义的严格开源许可证；如需要商业授权请联系仓库所有者。
