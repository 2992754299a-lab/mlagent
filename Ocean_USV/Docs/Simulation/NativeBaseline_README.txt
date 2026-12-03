原生海面基准 / Native Ocean Baseline
=================================

入口：Assets/Scenes/SampleScene.unity
基础 Prefab：本目录 NativeOceanBaseline.prefab
环境：Unity 6000.6.8f1、URP 17.6.0、Crest 5.6.3（现有本地包）。
本目录的场景资源独立复制，插件、Shader 和纹理仍依赖项目现有 Crest 包。

对象职责
--------
Environment：沿用 Boats 的天空、光照和后处理配置。
Water：WaterRenderer，管理原生海面显示、动态波、泡沫和查询。
Water/Waves：ShapeGerstner，生成背景波浪，绑定从 Boat/Moderate 复制的 NativeBoatWaves 波谱。
  同一对象的 ShapeFFT 已关闭，仅作为同波谱的对照源；任何时刻只启用其中一个。
Boat：一艘 Boats_AlignNormal，沿用示例的刚体、浮力、水阻和推进。
  FloatingObject：浮力、法线对齐及水阻；查询层保留 AfterAnimatedWaves。
  Controller + PlayerControl：官方推进转向和键盘输入，潜水功能关闭。
  Interactions：保留示例船首、船尾的两个 SphereWaterInteraction。
Main Camera：使用官方 LerpCamera，跟随 Boat/Camera Position，观察 Boat。
  CameraController 已关闭，不与船争用 WASD；没有额外相机切换事件。

操作
----
由用户打开 SampleScene 并进入 Play，点击 Game 视图后使用 W/S 前后、A/D 转向。
本阶段未接入旧工程的船体、浮力、水阻、PID 或附加惯性。
示例物理参数用于原生效果对照，不是实船标定值。

调参入口
--------
背景浪整体强度：选择 Water/Waves，调整已启用 Shape Gerstner 的 Weight，默认 1。
波形：展开 Spectrum 或打开 NativeBoatWaves.asset，调整各波长能量和 Chop。
方向、风速：已开启 Shape Gerstner 的局部 Override，直接在该组件调整；风速单位 km/h。
运行中编辑波谱：已开启 Evaluate Spectrum At Run Time Every Frame，便于调参；固定配置后可关闭以降低开销。
对照步骤和原生 C# 参数接口见本目录 GERSTNER_COMPARISON.txt。
NativeCalm.asset 保留为此前平缓波谱，不是当前默认波谱。
动态尾波：Water > Simulations > Dynamic Waves > Settings，绑定 NativeDynamicWaves.asset。
  保留 Horizontal Displace=9.66、Displace Clamp=0.3、Damping=0、Courant Number=1。
泡沫生成和残留：NativeFoam.asset。
  保留 Wave Foam Strength=3.27、Coverage=0.569、Foam Fade Rate=0.1。
  Fade Rate 越小通常保留越久；这不是严格的泡沫寿命秒数。
泡沫纹理与海水外观：NativeWater.mat。
水下效果材质：NativeUnderwater.mat，独立于共享 Crest 材质，避免编辑器状态写入共享资源。
船水作用范围：Boat 下首尾交互球的位置、Radius、Weight。

排查顺序
--------
没有尾波：先检查交互球是否接水、SphereWaterInteraction 和 Dynamic Waves 是否开启。
有尾波但没有白沫：检查波脊锐化/水平位移及 Foam 开关，再检查生成阈值和材质显示。
不要直接把水平位移改成零：原生波面压缩发泡依赖它，可能同时改变尾波和泡沫。
船不受键盘控制：先确认 Game 视图获得焦点，再检查 Controller 的 Control 引用。
相机不跟随：检查 LerpCamera 的 Target=Boat/Camera Position、LookAt=Boat。
泡沫应留在海面，不应将泡沫对象或历史场绑定到船体跟随移动。

本场景没有局部抬水、凹陷、波粒子输入，也没有固定的左右泡沫发射条。
保留背景 Gerstner 和船体动态波所需的海面位移；不应把所有海面位移一并关闭。
原生交互波和白沫属于实时近似，不代表完整船壳 CFD、破波卷气或已标定水动力。

恢复和验证
----------
原始 Boats/Boat/Wakes 示例保持不变，可用于对照。
本目录的材质/配置资产由本基准独立使用，调整时不要修改 Samples 或共享插件资源。
SampleScene 是 NativeOceanBaseline Prefab 的实例；项目根节点可通过 Prefab 恢复结构。
实施前 SampleScene 及校验报告保存在 Library/NativeBaselineBuild（Library 缓存不随 Git 保存）。
Gerstner 切换前的 Prefab、场景、泡沫设置与本次报告保存在 Library/GerstnerChange。

已完成 Editor 结构、引用、当前材质 Shader Pass 及相关 Compute Shader 导入检查。
未执行 Play、实船参数标定、全 Shader 变体构建或最终视觉验收。
用户验收：稳定漂浮；直航/转弯；尾波及泡沫生成；旧航迹残留与衰减；无持续报错。
现有 Crest 5.6.3 在 Unity 6.6 中仍有 SerializeReference/Serializable 编辑器兼容警告，
本阶段没有修改共享源码来消除它们。警告与 Play 时是否持续报错需分别核对。
