# KSP-HotDev

给 Kerbal Space Program 1.12.x 用的热重载开发工具 + 物理驱动的地形破坏原型。

- 稳定的加载器 + 可热替换 Payload：修改 C# 代码后不需要重启 KSP。
- 基于 PQS 高度注入的解析弹坑系统：支持圆形爆炸坑、斜撞击拉长坑、坑缘引水缺口、内陆干燥判断、建筑/载具伤害与存档持久化。
- 真实载具撞击检测：按撞击前质量与对地速度计算动能并换算 TNT 当量，自动生成对应弹坑。
- BDArmory 桥接接口：自动拦截爆炸/核弹事件并转成地形撞击。
- 小行星撞击电影录制：5° 掠地撞击、逐帧弹坑生长动画、低角度相机跟随、PQS 网格实时变形与最终重建。

> 本项目是开发原型/实验工程，不是成品游戏模组。弹坑采用解析高度场而不是在线连续介质求解，详见下文“物理模型与限制”。

## 演示

5° 近水平掠地撞击小行星动画（1280×720，30 fps，10 秒）：

- 视频：[docs/media/asteroid-impact-5deg.mp4](docs/media/asteroid-impact-5deg.mp4)
- 关键帧拼贴：[docs/media/asteroid-impact-5deg-contact.png](docs/media/asteroid-impact-5deg-contact.png)
- 参数记录：[docs/media/asteroid-impact-5deg-summary.txt](docs/media/asteroid-impact-5deg-summary.txt)

![小行星撞击关键帧](docs/media/asteroid-impact-5deg-contact.png)

![原生 PQS 弹坑俯视](docs/media/crater-native-topdown.png)

动画中撞击点、当量、弹坑尺寸、PQS 重建与真实地形高度注入均由游戏内模组实际执行；录制期间冻结游戏时间并按帧推进。

## 仓库结构

```text
src/KspHotDev.Loader/       稳定加载器：热重载、TCP 控制端口、Harmony 清理、Scenario 持久化
src/KspHotDev.Payload/      地形破坏 Payload
  TerrainPayload.cs         PQS 高度注入、弹坑事件管理、命令注册、PQS 聚焦与重建
  TerrainModel.cs           圆形/斜撞击/缺口解析剖面与存档序列化
  VesselImpactSystem.cs     真实载具触地检测（Part.HandleCollision / Vessel.CheckKill）
  BlastDamage.cs            建筑与载具部件爆炸伤害
  BdaBridge.cs              BDArmory 爆炸/核弹桥接
  TerrainExplosionApi.cs    对外提交爆炸/撞击的公开接口
  CinematicSystem.cs        小行星撞击动画录制与逐帧弹坑生长
  SceneDiagnostics.cs       诊断命令
  CraterVisualSystem.cs     旧版自建海面/弹坑覆盖渲染（当前未启用，保留作参考）
  WaterSim.cs               旧版浅水求解器（当前未启用，保留作参考）
tools/                      测试存档与端到端测试脚本
tests/                      失败 Payload 回滚测试
physics/                    离线三维 MLS-MPM 撞击求解器（Taichi/CUDA，结果不随仓库分发）
web/crater-preview/         Three.js 实时参数化撞击预览页
docs/                       物理阶段方案与演示素材
```

## 环境要求

- Windows x64，KSP 1.12.5（`KSP_x64.exe`）
- 已安装 Harmony（`GameData/000_Harmony/0Harmony.dll`）
- .NET SDK（工程目标框架 `net472`，通过 NuGet 引用 `Microsoft.NETFramework.ReferenceAssemblies`）
- PowerShell 5+
- 可选：ffmpeg（把小行星动画 PNG 帧序列编码成 MP4）；Python 3.11 + Taichi（运行离线物理）

## 快速开始

1. 配置本地 KSP 路径（该文件已被 `.gitignore` 忽略）：

```powershell
Copy-Item ksp-hot-dev.local.props.example ksp-hot-dev.local.props
# 编辑 ksp-hot-dev.local.props，把 <KspDir> 改成自己的 KSP 目录
```

2. 编译加载器与 Payload 并安装到游戏：

```powershell
.\ksphot.cmd install
```

会在 `GameData\KspHotDev\` 下安装加载器 DLL 与 `hotdev.cfg`。

3. 启动 KSP 到主菜单后检查：

```powershell
.\ksphot.cmd status
.\ksphot.cmd probe      # 预期: OK base|patched
```

4. 之后只改 Payload 时可热重载：

```powershell
.\ksphot.cmd build      # 编译并自动热重载
.\ksphot.cmd watch      # 监听源码，保存即编译
```

> 修改 `KspHotDev.Loader` 后需要重启 KSP。

## 常用命令

完整命令列表可通过 `.\ksphot.cmd status` 查看。所有命令通过 `.\ksphot.cmd cmd <name> [args]` 调用。

### 地形撞击

```text
terrain.impactat <body> <lat> <lon> <radius> [depthRatio]
terrain.obliqueat <body> <lat> <lon> <radius> [depthRatio] [angleDeg] [headingDeg]
terrain.explodeat <body> <lat> <lon> <yieldKt> [angleDeg] [headingDeg]
terrain.tsar
terrain.tsarat <body> <lat> <lon>
terrain.heightat <body> <lat> <lon>
terrain.list
terrain.restore <all|last|id>
terrain.rebuild [body]
terrain.screenshot
terrain.focusat <lat> <lon> [height]
terrain.unfocus
```

示例：

```powershell
.\ksphot.cmd cmd terrain.explodeat Kerbin -0.5 -75.5 1200 5 30
.\ksphot.cmd cmd terrain.heightat Kerbin -0.5 -75.5
.\ksphot.cmd cmd terrain.list
.\ksphot.cmd cmd terrain.restore all
```

### 真实载具撞击

- 自动检测任意已加载载具触地/崩穿地形：
  - `Part.HandleCollision(Collision)` 前缀处理普通触地碰撞；
  - `Vessel.CheckKill()` 前缀拦截高速穿透碰撞网格时的“崩穿地形”销毁路径。
- 撞击前每帧缓存整船质量与对地速度，撞击时按 `E = ½mv²`、`1 kt TNT = 4.184e12 J` 计算当量，并由速度方向计算撞击仰角/方位角。
- 默认当量低于 `1e-4 kt`（约 418 MJ）的碰撞只写日志，不写入地形。

调试命令：

```text
terrain.vesselimpacts                         查看检测器状态与最近一次载具撞击
asteroid.spawn <lat> <lon> <alt> <speedDown> [seed]   生成真实 KSP 小行星载具撞向地表
```

### 小行星撞击动画录制

```text
terrain.cine start [outDir] [lat] [lon] [yieldKt]
terrain.cine status
terrain.cine abort
```

- 默认在 Kerbin `lat=8.5, lon=-79.0` 生成一段 10 秒、30 fps、1280×720 的录制。
- 小行星沿相对水平面 5° 的掠地轨迹撞击地表，走 `TriggerYieldExplosion` 的斜撞击分支（`CreateObliqueEvent` / `EvaluateOblique`）。
- 撞击后不立即整球重建，而是按挖掘曲线 `scale(t) = 1 - (1 - t/T)^2.2`（T = 1.5 s）逐帧改写撞击区域 PQS 叶节点顶点，实现弹坑连续生长；录制结束后执行一次完整 `PQS.RebuildSphere()` 保持网格与持久化状态一致。
- 录制输出 PNG 帧序列和 `summary.txt`；视频编码示例：

```powershell
ffmpeg -framerate 30 -i frames-asteroid/frame_%04d.png -c:v libx264 -crf 17 -pix_fmt yuv420p asteroid-impact-5deg.mp4
```

> 录制期间会冻结游戏时间（`Time.timeScale=0`），小行星轨迹是物理当量驱动的脚本慢动作，不是自由轨道物理；小行星外观为程序化网格。不同分辨率/模组环境下云层与远山可能出现 LOD 视觉瑕疵。

### 诊断

```text
diag.vessel / diag.vessels / diag.camera / diag.terrain / diag.pqs / diag.ocean / diag.buildings
vessel.focus <name|index>
terrain.meshprobe
test.save / test.quicksave / test.quickload / test.loadflight / test.shift
```

## 物理模型与实现说明

- **基础地形从不被修改**：弹坑以 `ImpactEvent` 形式叠加在 `PQS.Mod_OnVertexBuildHeight` 的 Harmony 后置补丁里，渲染网格和碰撞体使用同一份高度；恢复只需删除事件。
- **弹坑剖面**：
  - 圆形爆炸坑：碗形 + 略外移的坑缘 + 外围抛射物裙边；
  - 斜撞击坑：沿去向往返不对称拉长，包含不对称坑缘与抛射物；
  - 坑缘缺口：可配置的切向高斯通道，用于引水；
  - 内陆干燥：通过 BFS 计算弹坑是否与海连通，不连通时钳制坑底不低于海平面，避免原版海面灌入；
  - 水体渲染完全交还原生 PQS + Scatterer，不创建自建海面/覆盖层。
- **当量与坑尺寸**：`D = 372 · (yieldKt / 104)^(1/3)`（米），深度与坑缘按比例；当量来自爆炸命令、BDA 事件或载具动能换算。
- **伤害链路**：`BlastDamage` 在 PQS 重建后重新拆除受影响建筑，并处理载具部件爆炸、推力与 8 秒兜底扫描。
- **对 PQS 细节目标的修正**：KSP 原版 `PQSMod_CelestialBodyTransform.OnPreUpdate` 每帧会把 `PQS.target` 重置为活动载具，导致远离飞船的撞击点无法细分；本模组在聚焦覆盖期间跳过该重置，并在 `OnSphereStart` 后写回聚焦目标。
- **已知限制**：
  - 完整 `PQS.RebuildSphere()` 在测试环境中约 2–3 秒主线程阻塞，正式模组应改为局部 patch 更新；
  - 解析剖面不是在线三维连续介质计算；离线 MLS-MPM 求解器在 `physics/` 中单独运行，尚未接入游戏主循环；
  - Kerbin 原生 PQS 顶点间距为数十米量级，几米级的小弹坑在视觉上不可见；
  - 多次连续 PQS 重建配合 Parallax 等修改地形的模组时，测试环境出现过崩溃，请自行评估兼容性；
  - `CraterVisualSystem.cs` 与 `WaterSim.cs` 是早期自建水面/覆盖渲染实验，当前 `_visuals=null` 未启用。

## 对外接口（BDArmory / 其它模组）

```csharp
// 只提交当量（默认垂直撞击）
TerrainExplosionApi.SubmitExplosion(Vector3 worldPosition, double yieldKt, string source);

// 完整的撞击请求
TerrainExplosionApi.SubmitExplosion(new TerrainExplosionRequest
{
    WorldPosition = worldPosition,
    YieldKt = 1200.0,
    ImpactAngleDeg = 5f,   // 90 = 垂直，越小越掠射
    HeadingDeg = 30f,
    Source = "my.mod",
    WeaponName = "example",
    ApplyBlastDamage = true,
});
```

内置 BDArmory 桥接会拦截 `BDArmory.FX.ExplosionFx.CreateExplosion` 与 `NukeFX.CreateExplosion`，把 kg TNT / kt 当量转换为地形撞击。

## 离线物理与网页预览

- `physics/`：独立三维 MLS-MPM 撞击求解器（Hencky 弹性 + Drucker-Prager 塑性、刚体-地面动量守恒耦合、形状/入射角/速度/材料参数），详见 [physics/README.md](physics/README.md)。大型计算结果（`physics/results/`）不随仓库分发。
- `web/crater-preview/`：Three.js 实时参数化撞击预览页，详见 [web/crater-preview/README.md](web/crater-preview/README.md)。`vendor/` 内为 Three.js 及其 MIT 许可代码。

## 许可证

本项目采用 **MIT Non-Commercial License（MIT-NC）**，见 [LICENSE](LICENSE)。

- 允许个人、教育、研究等**非商业用途**下的使用、复制、修改、合并、发布、分发与再许可；
- **禁止任何直接或间接的商业用途**；商业使用需事先取得版权持有人的书面许可；
- 需保留版权声明与许可声明，软件按“原样”提供、不附带任何担保。

注意：由于包含非商业限制，MIT-NC 不属于 OSI 定义的严格开源许可证；如需要商业授权请联系仓库所有者。
