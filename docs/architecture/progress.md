# 治理进度与优化任务池

## 运行约束

- 工作位置：隔离 worktree `goldeye`，工作分支 `kuailiaojie/refactor-architecture-entropy-governance`，基线 `e14f596`。
- 保持产品行为、JSON 字段与枚举、Store 身份和多架构交付；没有远端推送或商店提交授权。
- 环境：PATH 上的 dotnet 只有运行时；使用用户目录 `.dotnet/dotnet.exe`（SDK 8.0.427，符合 global.json 的 latestPatch）。不修改 SDK 要求规避环境问题。

## 基线证据（2026-12-10）

- `python tools/validate_ui_regressions.py`：通过。
- `.dotnet/dotnet.exe build EyeCare/EyeCare.csproj -c Release -p:Platform=x64 -r win-x64 --no-restore`：基线退出码 0，0 警告、0 错误。
- 工作树原始干净；本批所有构建均在当前隔离 worktree 执行。
- 无现成领域测试；本批新增直接编译生产纯 C# 源码的行为测试，不复制算法到测试代码。

## 批次记录

| 批次 | 状态 | 完整边界 | 验证/复审 |
| --- | --- | --- | --- |
| A：地图与滤镜策略 | 已完成 | 设置/环境 -> 单一策略快照 -> 两渲染后端；统一色温数学与周期应用 | 行为 19/19；架构/UI 门禁通过；x64/x86/ARM64 构建通过；独立复审无发现 |
| B：休息状态归一 | 已完成 | 领域暂停原因与即时状态 -> Timer/概览/小组件；状态快照携带有效状态与原始休息事实 | 行为 32/32；休息/滤镜/UI 门禁通过；x64/x86/ARM64 构建通过；独立复审无发现 |
| C：开关规则与约束 | 已完成 | 亮度显式启用规则迁移至 `AppSettings.SetBrightnessEnabled`；保留 JSON 迁移、场景预设和快捷键语义 | 行为 38/38；UI/滤镜/休息门禁通过；x64/x86/ARM64 构建通过 |
| D：托盘命令去重 | 已完成 | `WM_COMMAND` 与弹出菜单结果统一调用服务内部 `DispatchCommand`；删除无调用方的 `RefreshMenu` | 行为 38/38；服务回归 13/13；三项门禁及三架构构建通过；diff 自查完成 |

### 批次 A 实际闭环

- **新增权威实现**：`FilterPlan` 负责一次性计算全屏、应用避让、模式、色温、强度、亮度和硬件背光计划；`GammaRampCurve` 负责 ICC/线性曲线缩放。
- **完成迁移**：`App.ApplyFilters()` 捕获一次设置/环境并把同一计划交给 Overlay 与 Gamma；昼夜分钟刷新归 App；显示器变化重建后重新应用同一入口。
- **删除替代项**：后端设置与 App 状态回读、Overlay 私有昼夜 Timer、Overlay 色温 alpha 计算、Gamma 私有色温/曲线数学、孤立 `BuildRamp` 和 `GenerateLinearRamp` 均已删除。
- **测试与门禁**：`dotnet run --project tests/EyeCare.BehaviorTests/EyeCare.BehaviorTests.csproj -c Release` 输出 19 passed / 0 failed；`python tools/validate_filter_architecture.py` 通过；`python tools/validate_ui_regressions.py` 通过。
- **构建**：x64、x86、ARM64 Release 构建均退出码 0，0 警告、0 错误。
- **独立复审**：针对当前 diff 的多角度只读复审未发现可确认缺陷；硬件、真实桌面和 CI 仍未在本地执行。

### 批次 B 实际闭环

- **新增权威实现**：`BreakStatusSnapshot` 携带有效运行状态、原始 `IsOnBreak`、计数、工作间隔和进度；`BreakReminderService` 注入全屏/idle 事实并发布快照。
- **完成迁移**：概览页由 `StatusChanged` 消费快照并保留中文文案；桌面小组件接收快照，保留其与概览不同的关闭提醒展示语义；App 仅提供事实委托，不再由服务反向读取 `App`。
- **删除替代项**：删除 `GetCurrentStatus()`、概览的 `WorkTick` 文案/进度推导、小组件的八参数状态 API 和小组件自行推导的全屏/idle 暂停逻辑。
- **测试与门禁**：行为测试输出 32 passed / 0 failed；`python tools/validate_break_architecture.py`、`python tools/validate_filter_architecture.py`、`python tools/validate_ui_regressions.py` 均通过；`git diff --check` 通过。
- **构建**：x64、x86、ARM64 Release 构建均退出码 0，0 警告、0 错误。
- **独立复审**：两个普通模型复审因上游限流未产生结果；随后同模型独立 fork 只读复审未发现可确认缺陷。真实桌面、全屏、idle、多显示器和远端 CI 未执行；没有用测试或编译冒充桌面验收。
- **保留边界**：计时字段跨线程同步仍未解决；不可变快照不等于原子读取计时字段。启动应用会触发显示滤镜、注册热键和本地设置/统计写入，因此本轮没有直接启动或执行提权安装器。

### 批次 C 实际闭环

- **新增权威实现**：`AppSettings.SetBrightnessEnabled(bool)` 只负责显式开关的亮度阈值与启用标记成对更新，不改变 JSON 属性 setter。
- **完成迁移/删除替代项**：托盘、概览、滤镜页的三套 `>= 0.999 → 0.85` 控制流均删除，统一调用模型方法；滤镜页复用 `_loading` 的现有同步路径更新滑块，避免中途触发保存。
- **行为基线**：六项新契约覆盖阈值、禁用保留自定义值、无关设置、原色预设及 JSON 顺序；RED 输出 36 passed / 2 failed，最小实现后 GREEN 输出 38 passed / 0 failed。
- **验证**：`dotnet run --project tests/EyeCare.BehaviorTests/EyeCare.BehaviorTests.csproj -c Release`、三项 Python 门禁和 `git diff --check` 均通过；x64/x86/ARM64 Release 构建均为 0 警告、0 错误。
- **复审范围**：本批 diff 自查无额外发现；全分支独立复审在最后一个批次后统一执行。真实桌面未启动、远端 CI 未执行。
- **Ruling**：不把显式开关规则放入属性 setter，也不迁移旧 JSON 加载或快捷键到这个方法；否则会引入反序列化顺序依赖或改变产品语义。保留少量固定迁移数字的代价小于破坏存量行为。

### 批次 D 实际闭环

- **完成迁移/删除替代项**：`WM_COMMAND` 和 `TrackPopupMenu(TPM_RETURNCMD)` 的返回值共用 `TrayIconService.DispatchCommand(uint)`，七条命令映射只保留一处；全仓调用方检查确认 `RefreshMenu` 只有声明后，删除该空方法。
- **保留契约**：`WM_COMMAND` 仍仅解析 `wParam` 低位字，托盘回调仍解析 `lParam` 低位字；取消菜单的 0 和未知命令不产生事件；菜单返回后仍先发送 `WM_NULL`、销毁菜单再分派；服务只发布事件，App 继续将回调调度至 UI。
- **验证**：使用 `/c/Users/kxin/.dotnet/dotnet.exe` 执行行为测试和服务回归，分别为 38 passed / 0 failed、13/13 passed；`python tools/validate_filter_architecture.py`、`python tools/validate_break_architecture.py`、`python tools/validate_ui_regressions.py` 及 `git diff --check` 均退出码 0。同一 SDK 执行 `build EyeCare/EyeCare.csproj -c Release -p:Platform=<架构> -r <RID> --no-restore`，x64/win-x64、x86/win-x86、ARM64/win-arm64 均为 0 警告、0 错误。
- **复审范围**：逐项对照旧的七条映射和两层异常保护完成 diff 自查；现有自动检查不覆盖真实托盘菜单交互，本批未新增复制映射的测试。独立复审、真实桌面点击和远端 CI 未执行，全分支独立复审仍待完成。
- **Ruling / Deletion Test**：保留服务内部私有方法，不引入命令总线、接口或新枚举；删除该方法会恢复两套命令映射，删除 `RefreshMenu` 不影响每次打开菜单时读取最新设置的行为。取舍见 ADR-005。

每批完成后，在这里记录实际命令、退出码、删除项、复审结论与未覆盖场景；不要用计划冒充验证结果。

## 优化任务池

| 优先级 | 任务 | 分类/边界 | 状态 |
| --- | --- | --- | --- |
| P0 | 建立直接运行生产 C# 的领域行为测试和 CI 门禁 | 测试/工具链 | 已完成（行为/UI/架构门禁已接入 build workflow） |
| P1 | 滤镜启停/昼夜/全屏/避让规则单一来源，移除渲染器 -> App 反依赖 | 领域/状态/模块边界 | 已完成（批次 A） |
| P1 | Gamma 曲线数学纯化；删除没有真实调用方的 BuildRamp 兼容入口 | 重复/基础设施 | 已完成（批次 A） |
| P1 | 休息暂停判定与当前状态单一来源，展示不再独立推导 | 领域/UI/状态 | 已完成（批次 B；计时字段跨线程同步另列后续任务） |
| P1 | 亮度开关 100% -> 85% 行为统一，保留旧 JSON 迁移 | 配置/领域 | 已完成（批次 C） |
| P2 | 统计返回内部可变对象，改快照并测兼容性 | 数据访问/状态 | 待评估 |
| P2 | 设置写入原子性和退出防抖竞态 | 数据访问/错误处理 | 待评估；单独批次 |
| P2 | 休息 Timer、手动命令和快照捕获的线程一致性 | 状态/并发 | 待评估；B 仅统一规则，未改变线程模型 |
| P2 | 托盘命令重复分派与空 RefreshMenu | 规范化/删除 | 已完成（批次 D） |
| P2 | 版本号 manifest / csproj / 本地脚本归一 | 构建配置 | 待评估，不修改 CI 单调包版本策略 |
| P2 | 页/窗口主题薄包装和场景按钮样式重复 | UI 设计规范 | 待评估，避免新增无价值控件层 |
| P2 | 服务与存储缺少可观察失败；日志大小限制不一致 | 错误/可观测性 | 待评估，不加入自动重试或吞错框架 |
| P3 | 原生声明重复、窗口 DPI/定位所有权 | 基础设施/UI | 先核查 ABI 与真实语义，禁止机械合并 |

## 待确认／本轮不自动改变

1. 工作间隔模型 1–180 分钟与 UI 1–120 分钟、短休息模型与 UI 上限不同：存量兼容输入域不能为形式统一缩小。
2. 默认 CurrentProfile=Office 与初始参数不是 Office：改默认值影响新用户行为，须产品确认。
3. `AutoBrightness` 无实现但已序列化：保留字段；不要凭名字补新功能。
4. 全屏暂停启用时，软件滤镜与 DDC/CI 背光一并暂停，硬件恢复原值；关闭全屏暂停时两者都不因全屏而暂停。main 回归检查覆盖该契约；实机 DDC/CI 行为仍需验证。
5. 是否把静态组合根整体替换为 MVVM/DI：重大架构变更，不是当前安全治理批次。
6. Gamma 启动时“疑似残留暖色 -> 线性曲线”的 ICC 判断与 DDC/CI 物理显示器识别策略涉及硬件行为，不在未验证条件下调整。
7. 真桌面与多显示器/HDR/DDC/CI 需要交互及硬件验证。构建与纯规则测试不能证明这些场景已验证。

## 暂停与恢复

恢复时先检查 git 状态、已有批次提交与本文件；重跑关键命令。不要删除其他 worktree，不要使用共享 stash，不要推送触发生产发布。
