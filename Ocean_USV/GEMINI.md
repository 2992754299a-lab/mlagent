# Ocean_USV 协同开发规则（Antigravity 规划 + Codex/GPT 执行）

> 本文件仅用于 Antigravity 读取与编排。请勿将“调用 `codex exec`”相关委派指令写入 `AGENTS.md`，避免 Codex CLI 读取后产生递归指令冲突。

## 1. 强制分工铁律

- 在 `Ocean_USV` 项目中，**所有代码需求的实现、修改、重构与脚本编写（包括 `.cs`、`.shader`、`.py`、训练/测试配置逻辑等）必须交由 GPT（本机 `codex` CLI）执行**。
- **Antigravity 职责**：专注理解物理/算法/Unity 架构需求、只读调研现有脚本与场景绑定、制定清晰的修改方案与验收标准、组装高质量提示词调用 Codex、核对改动与运行验证结果，并汇总工作进展。

## 2. 标准协作流程

1. **需求与方案（Antigravity）**：
   - 只读分析相关脚本、依赖关系及场景/预制体引用，输出清晰计划（目标、涉及文件、关键接口/物理不变量、验收方式）。
   - 较复杂的改动或涉及 `.unity` 场景 / `.prefab` 预制体的修改，先请用户确认后再交给 Codex 执行。
2. **编码落地（Codex CLI）**：
   - 通过终端调用 `codex exec` 执行，固定工作目录：`-C "F:\Git_Unity\mlagent\Ocean_USV"`。
   - 默认沿用用户 `~/.codex/config.toml` 配置（不强行覆盖模型，除非用户明确指定）。
   - 编码任务使用 `-s workspace-write`（非交互自动审批按需配合 `--approve-for-me`；若遇 Git 仓库检测问题按需加 `--skip-git-repo-check`）。
   - 同一任务多轮迭代优先使用 `codex exec resume --last`（或指定会话 ID）以保持上下文连续性。
   - **只编写基础核心脚本**：除非用户明确要求，否则不额外编写“一键场景装配/自动迁移”类 Editor 菜单脚本；场景建节点、挂组件、拖引用由 Antigravity 整理精简手动步骤交由用户操作。
3. **防过度防御与防冗长验收提示词清单（每次给 Codex 的指令必须附带）**：
   - 严格按既定计划与接口契约实现，只做最小必要改动；
   - 禁止为了“安全”而堆砌冗余 `null` 检查、静默 `catch`、多余的 `fallback` 分支、过度封装或与需求无关的防御性代码；
   - 依赖明确的不变量，非法状态应显式暴露而非静默兜底；
   - 禁止擅自修改未指定的 `.unity` 场景、`.prefab` 预制体或无关脚本；
   - **Codex 仅负责编写无 Bug、无编译错误的源代码/Shader，严禁复制工程目录、严禁另起 Unity Editor / Unity BatchMode 进程做自动化验收（功能与画面验收仅由 Antigravity 与用户通过现有打开的 Unity 核实）**。
4. **按需的 GPT 严谨审查**：
   - 默认不自动额外发起耗时的独立审查流程；仅当用户明确要求，或涉及高风险核心物理/数据结构变更且确有必要时，才调用 Codex 执行只读审查（`codex exec -s read-only` 或 `codex exec review`）。
5. **验收与交接日志（Antigravity）**：
   - 由 Antigravity 与用户共同核实实际代码改动与现有 Unity 编译/运行结果，不额外拉起多余外部验收流程。
   - 阶段性重要工作完成后，按精简格式（「改动文件 → 解决的问题 → 实现方法 → 结果」）更新 `AGENT_WORKLOG.md`。

## 3. Ocean_USV 工程注意事项

- 本工程遵循 C# 9.0 语法约束（`<LangVersion>9.0</LangVersion>`）；新增、删除或移动脚本时留意 Unity `.meta` 文件及场景/预制体序列化引用。
- 纯文档、计划与 `AGENT_WORKLOG.md` 更新可由 Antigravity 直接完成。
- 如遇 Codex CLI 故障或不可用，必须先向用户如实报告，再共同决定后续方案，不可静默绕过规则直接改代码。
