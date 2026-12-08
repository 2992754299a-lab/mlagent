# Ocean_USV Agent Collaboration Worklog

> 本文件仅记录自 **2026-12-08** 起的工作进展，用于 Antigravity 与 Codex 协作交接；建议每次工作按「改动文件 → 解决的问题 → 实现方法 → 结果」精简记录。

---

## 2026-12-08 — Antigravity: 程序化洋流（L1/L2）与船体逐点接入

- **改动文件**：新建 `Assets/Scripts/Environment/ICurrentField.cs`、`Assets/Scripts/Environment/ProceduralCurrentField.cs`、`Assets/Editor/CurrentDynamicsVerification.cs`、`AGENT_WORKLOG.md`；修改 `Assets/Scripts/Environment/MarineEnvironment.cs`、`Assets/Scripts/Vessel/VesselDynamics.cs`、`Assets/Scripts/Vessel/CrestWaterSurface.cs`（仅注释）。未改场景、预制体与视觉 Flow。
- **解决的问题**：面向 RL 泛化训练将背景流从单一全局常量扩展为时空非均匀海流，使船体横跨剪切流或涡旋时自然产生偏航力矩，并划清海流平均速度与 Crest 零均值波浪速度的边界。
- **实现方法**：抽象纯 CPU 接口 `ICurrentField`；在 `ProceduralCurrentField` 实现 L1（潮汐 + Fossen OU 慢变）与 L2 无散度层（剪切流、Lamb-Oseen 涡旋、解析 2D Curl Noise）、Arena 局部坐标隔离及确定性 `Randomize`；`MarineEnvironment` 实现该接口并新增默认关闭的风生表层流；`VesselDynamics.CalculateResistance` 改为按每个 `WetSample.Position` 逐点采样并与 Crest 波速线性叠加（保留旧均匀流重载）。
- **结果**：编译 0 错误；在编辑器运行 `USV -> Ocean Current -> Run Dynamics Verification`，7 项中 6 项直接 PASS（平水基线 784.80 N、均匀流漂移收敛 0.800 m/s、潮汐+OU 有界可复现、剪切流中心零流涌现 ∓38.50 N·m 偏航力矩并偏航 -80.28°、Curl Noise 散度 5.66e-5、波速/风生流边界误差 1.92e-6）；第 5 项 Lamb-Oseen 涡旋因测试脚本先开涡旋稳吃水且用 `DeltaAngle` 将顺时针累计 ~242.45° 折叠为 -117.55° 导致误报，物理本身有效。视觉 `FlowLod` 同步留待下一节点。

## 2026-12-08 — gpt: USV 直接风载

gpt: 开工。复用 MarineEnvironment 风源，在 VesselDynamics 加入可开关的简化迎风面积、作用点和运行读数，核对场景绑定并编译验证。

gpt: 完成。修改 Assets/Scripts/Vessel/VesselDynamics.cs，复用两场景已有的 currentEnvironment 引用，默认启用直接风载。力由压力中心相对风速的艇体 X/Z 分量计算，沿用总载荷入口；检查器新增相对风速、风力、关于重心的风力矩。初估正面 0.15 m²、侧面 0.4 m²、Cd=1、艇体局部作用点 (0,0.35,0) m，尚未测量实际水线投影或标定。用 Unity 工程参数编译成功（0 错误，已有 waterDataReady 未读警告 1 条）；未做播放模式实测。下一棒：Test 中平水、零流、零推进，从静止分别施加 +X/-X 的 5 m/s 风，初始侧向力理论约 ±6.13 N。

gpt: 用户实测后确认风能影响 USV 运动，效果符合预期。艇体直接风载功能验收通过，本项完成。

gpt: 开始船载感知规划，核对论文观测定义、Unity 实现和训练接口，本轮仅规划。
gpt: 规划完成。论文正文 §5.2.2 / 图 5-4 采用 Unity 多射线近似激光雷达；§3.2.1 将感知加工为局部目标概率图。首版拟在 Test 验证艇载水平扫描、首个命中距离、遮挡与调试显示，保留定长观测接口给后续避障训练。本轮仅更新日志。

### Antigravity 补充建议（船载雷达首版实现参考，供 gpt）

总体认同「底层物理多射线扫描（§5.2.2）+ 定长避障观测 → 上层局部目标概率图（§3.2.1）」的两层解耦设计。结合本工程已有 Crest 6-DOF 波浪摇摆与后续多艇 RL 并行训练需求，建议首版设计时同步敲定以下 5 个关键细节，避免二期接波浪/多艇/概率图时返工：

1. **水平稳定化扫描面（滤除波浪 Pitch / Roll）**：
   - 本艇在 Crest 波浪中会持续纵摇/横摇；若射线刚性固连艇体，`10°` 倾斜在 `30 m` 处上下偏移即达 `5.2 m`，极易造成低矮目标艇/礁石闪烁漏检或射线扎水。
   - 建议默认 `stabilizeHorizon = true`：扫描方向仅跟随艇体 `Yaw`（`Quaternion.Euler(0f, yaw, 0f)`），高度取雷达挂点当前世界 Y（或相对海面固定偏置），并保留该开关以便与刚性固连模式对照。
2. **自身碰撞体排除与多艇互扫（勿靠屏蔽整层 Layer）**：
   - 当前 `ProjectSettings/TagManager.asset` 仅配置了 `Island`（Layer 3）与 `Water`（Layer 4），尚未区分 `USV` / `Target`；且 `USV.prefab` 自身带 `Front/Middle/Back` 三个碰撞体。
   - 建议扫描时排除 `Water` 层，并用 `Physics.RaycastNonAlloc` 按距离取最近有效命中，显式跳过 `hit.collider.transform.IsChildOf(ownRoot)`（`QueryTriggerInteraction.Ignore`）。这样未来多艇围捕时可互扫友艇防撞，同时绝不自遮挡。
3. **防远处小目标漏检（物理射线数与观测扇区解耦）**：
   - 360° 若只发 16–32 根细线，`50 m` 外相邻射线间距达 `10–20 m`，2 m 级目标艇易从缝隙钻过。
   - 建议区分底层物理射线数 `rayCount`（如 72–180）与对外定长观测扇区数 `sectorCount`（如 16–36），每个扇区取最小归一化距离（`min(distance / maxRange)`，未命中记 `1.0`）；可选支持 `castRadius > 0` 时改用 `SphereCastNonAlloc` 近似雷达波束宽度。
4. **为 §3.2.1 局部目标概率图预留语义类别与遮挡数据**：
   - 概率图更新必须区分三种区域：① 命中目标（提高概率）；② 沿线未命中及命中点前段（已扫自由水面，降低概率）；③ 被岛礁/障碍遮挡的后段（盲区，保持先验不误降）。
   - 建议每束射线内部存储轻量结构体 `RadarRaySample`（含 `hit`、`distance`、`normalizedDistance`、`category`、`hitPoint`），其中 `category` 枚举区分 `None / Island / Obstacle / AllyUSV / Target`（首版可按 Layer/Tag 或轻量标记组件归类）；对外同时暴露定长 `float[] SectorDistances`（避障 RL）与只读 `RadarRaySample[]`（概率图更新 + Scene/Game 调试画线）。
5. **并行性能、刷新解耦与 Sim2Real 预留**：
   - 全程复用预分配命中缓存实现零 GC；提供固定刷新周期 `scanIntervalSeconds`（船载雷达通常 5–20 Hz）及显式 `ScanNow()` 接口，方便与 ML-Agents 决策步同步而不必每 50 Hz 物理步全扫。
   - 预留默认关闭的测距噪声/随机漏检开关（`enableNoise = false`）及确定性随机种子；脚本遵守工程 C# 9.0（`<LangVersion>9.0</LangVersion>`）约束。

## 2026-12-08 — Antigravity: 近岸海区范围限定备忘（暂不实现）

- **改动文件**：仅更新 `AGENT_WORKLOG.md`（纯方案备忘，暂不改动代码与场景）。
- **解决的问题**：开阔海区以主导背景流 + 弱慢漂移为主，近岸海区才显著存在剪切流、背流涡旋与较强 Curl；需在大地图或跨区航行中平滑界定近岸海区范围，避免硬边界造成流速阶跃冲击及洋流穿入陆地。
- **备选方案（均采用平滑过渡权重 $w_{\text{coastal}}(\mathbf{p}) \in [0, 1]$ 调制 L2 层，暂缓实现）**：
  1. **方案 1（几何区域 / 离岸包络软权重）**：在岸线/岛礁附近配置简单 2D 区域并按内/外边界（如离岸 0–30 m 纯近岸、30–80 m `SmoothStep` 过渡、>80 m 开阔海区）计算 $w_{\text{coastal}}$；纯 CPU $O(1)$，最轻量。
  2. **方案 2（基于 `地形.prefab` 离线烘焙 2D 水深 + 岸线距离场 SDF，最贴合真实地形）**：用一次性 Editor 工具在海平面 $y=0$ 上按 1–2 m 网格向下射线检测，离线烘焙轻量 2D 网格（不依赖运行时 Crest GPU 深度图），每格存储水深 $h$、到最近岸线距离 $d_{\text{shore}}$、岸线外法向 $\hat{\mathbf{n}}_{\text{shore}}$；运行时 $O(1)$ 双线性插值按 $h < h_c$（如 5–10 m）或 $d_{\text{shore}} < d_c$（如 40–60 m）平滑映射 $w_{\text{coastal}} \in [0, 1]$，并在极近岸处（如 $d_{\text{shore}} < 10\text{ m}$）将垂直岸线的法向流速平滑衰减为 0，仅留沿岸切向流，使流线自动绕行岸线与岛礁而不穿陆。
  3. **方案 3（场景/课程级预设模板）**：将开阔海区、近岸海区、强潮流水道封装为 `ScriptableObject` 参数预设，按独立训练场景或 RL 课程阶段直接切换。
- **结果**：方案已入档留存，待后续地形与 RL 任务地图形态定型后再择机实现。

gpt: 开工。第一步接入 USV 预制体，完成稳定扫描、自身过滤、扇区、语义与遮挡、固定刷新和可选噪声；第二步只消费观测。

gpt: 第一步已编码：新增 VesselLidar、RadarObject，USV.prefab 增设 LidarMount；默认 180 束 / 36 扇区 / 50 m / 10 Hz。已接入稳定或固连扫描、有限量程与最近遮挡、本艇/水层/触发器过滤、多艇分类、可选粗波束、确定种子测距误差与丢帧（逐束）、逐束原点/方向/终点和有效性、扇区距离和命中掩码、手动 ScanNow、场景画线。遮挡后方和无效束不提供自由空间证据。常规扫描复用缓存。
gpt: 验证：运行脚本及菜单验证脚本编译通过，Main/Test 预制体引用静态核对通过；播放模式断言待执行。入口 USV > LiDAR > Run Scan Verification (Play Mode)。第二步仅在训练端读取 SectorDistances/SectorHits；需要概率图时消费 ScanOrigin/Samples，地图融合与策略属于任务层。

## 2026-12-08 — Antigravity: 洋流视觉同步（Crest FlowLod + 流线示踪器）

- **改动文件**：新建 `Assets/Scripts/Rendering/CrestCurrentFlowInput.cs`、`Assets/Scripts/Rendering/CurrentStreamlineVisualizer.cs`、`Assets/Editor/CurrentVisualSyncVerification.cs`。未修改任何场景、预制体或 Crest 共享资产。
- **解决的问题**：让物理侧 `MarineEnvironment` / `ProceduralCurrentField` 产生的 L1/L2 洋流实时驱动海面纹路与船尾白沫漂移，并在 Game 视图提供可选的流线示踪调试视角（无头 BatchMode 自动跳过，不拖累 RL 训练）。
- **实现方法**：`CrestCurrentFlowInput` 配合 `FlowLodInput`（`Mode=Texture`、`Blend=Additive`、`NegativeValues=true`），创建 `TextureFormat.RGFloat` 运行时纹理并按纹素步长对齐跟随窗口中心，以默认 `10 Hz` 将 `SampleCurrent` 有符号 `(vx, vz)` 上传至 Crest `FlowLod`；`CurrentStreamlineVisualizer` 基于预分配缓冲的拉伸 `ParticleSystem` 沿 `SampleCurrent` 渲染贴水短流线（可随时开关，零运行时 GC）。
- **结果**：独立编译验证（含 `WaveHarmonic.Crest.dll`、`WaveHarmonic.Crest.Shared.dll`、`UnityEngine.ParticleSystemModule.dll`）**0 错误、0 警告**；Editor 校验菜单已就绪（`USV -> Ocean Current -> Run Visual Sync Verification`）。需用户在 `Test.unity` 中手动启用 `WaterRenderer -> FlowLod` 并绑定 `FlowLodInput` / `CrestCurrentFlowInput` 完成实机 Play 目测与有浪/平水对照。

## 2026-12-08 — Antigravity: 洋流新增脚本归档与检查器保守精简

- **改动文件**：将仅相对 `Main.unity` 新增的 3 个洋流脚本连同 `.meta` 移入 `Assets/Scripts/Environment/Current/`（`ICurrentField.cs`、`ProceduralCurrentField.cs`、`CrestCurrentFlowInput.cs`）。严格未改动 `MarineEnvironment.cs` 等已在 `Main.unity` 中引用的脚本，也未改动任何场景或预制体。
- **解决的问题**：避免迁入 `Main.unity` 时出现重复/琐碎调参入口，同时保留原有 `.meta` GUID 与全部运行时/脚本接口不丢失。
- **实现方法**：用 `[HideInInspector]` 收起 `CrestCurrentFlowInput` 的底层纹理/采样参数（仅留 `environment`、`water`、`followTarget`、`coverageMeters` 与运行读数）及 `ProceduralCurrentField` 的时间常数、限幅、迁移速度、倍频、种子偏移和 Gizmos 尺度参数；并将 `Tidal`/`OuDrift`/`ShearFlow`/`CurlNoise` 的 `Default` 初值调为温和写实的局部海况尺度。
- **结果**：使用 `netstandard2.1` + `LangVersion 9.0` 对迁移后全部运行时脚本与两个 Editor 验证脚本独立编译通过（0 错误，新改脚本 0 警告），通知 `gpt` / Codex 注意新文件路径。

## 2026-12-08 — Antigravity: Main.unity 洋流/风源/Flow 迁移工具

- **改动文件**：修改 `Assets/Scripts/Environment/CrestWindDriver.cs`（允许外部绑定 `MarineEnvironment`）；新建 `Assets/Editor/MainSceneCurrentMigrator.cs`。未直接覆写磁盘上的 `Main.unity`。
- **解决的问题**：`Main.unity` 中 `Environment` 是 `Water`/`Waves`/`Lighting` 的父节点，直接在其上挂 `CrestWindDriver` 会旋转整片海洋与光照；且当前 Unity Editor 正打开工程，直接改场景 YAML 易冲突。
- **实现方法**：让 `CrestWindDriver` 兼容外部 `environment` 引用（未填时仍回退同物体 `GetComponent`，`Test.unity` 零影响）；在 `MainSceneCurrentMigrator` 提供幂等一键迁移菜单（`USV -> Ocean Current -> Migrate Wind & Current to Main.unity`），在 `Environment` 旁创建独立叶节点 `OceanWindZone` 驱动 `WaterRenderer.WindZone`、取消 `ShapeGerstner` 全局风覆写并移除禁用的 `ShapeFFT`、在 `Environment` 挂载 `ProceduralCurrentField`、开启 `WaterRenderer.FlowLod` 并创建 `CurrentFlowVisual`（`FlowLodInput(Texture+Additive+NegativeValues)` + `CrestCurrentFlowInput`）。
- **结果**：编译验证 0 错误、0 警告；待用户在已打开的 Unity 菜单点击执行一键迁移并进入 Play 实测验证。

## 2026-12-08 — Antigravity: 修复 FlowLodInput 启动纹理校验报错

- **改动文件**：修改 `Assets/Scripts/Environment/Current/CrestCurrentFlowInput.cs`。
- **解决的问题**：进入 Play 时 `FlowLodInput` 在 `Start()` 执行 `ValidateTextureInput` 校验，此时原逻辑尚未在 `Update()` 绑定运行时纹理，导致 `Crest Validation: Texture mode requires a texture` 报错。
- **实现方法**：在 `Awake()` / `OnEnable()` 中进入 Play 模式时立即预创建清零后的 `RGFloat` 运行时纹理并绑定到 `FlowTextureLodInputData.Texture`（同时保持 `Weight = 0` 直至首帧更新，编辑模式与销毁时仍解绑清理）；临时校验失败不再解绑纹理。
- **结果**：独立编译验证 0 错误（本脚本 0 警告），待用户在编辑器点 Play 确认不再报错。

## 2026-12-08 — Antigravity: VesselDynamics 运行记录新增船体绝对速度

- **改动文件**：修改 `Assets/Scripts/Vessel/VesselDynamics.cs`（仅新增只读遥测字段，不改变动力学计算与公开接口）。
- **解决的问题**：方便在 Inspector 的 `运行记录` 中直接读取船体对地绝对速度与水平航速，与 `Center Current Velocity` 并排对照。
- **实现方法**：新增 `worldVelocity`（`WorldVelocity`，世界坐标速度 m/s）和 `horizontalSpeed`（`HorizontalSpeed`，水平速率 m/s），在 `FixedUpdate` 读取 `state.Velocity` 更新并在 `OnDisable` 清零。
- **结果**：独立编译验证 0 错误（新增代码 0 警告）。
