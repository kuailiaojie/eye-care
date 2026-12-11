# 架构地图与协作边界

本目录是架构治理的工程记录，不是新功能规格。目标：在保留现有行为、JSON 和 Store 契约的前提下，逐批删除重复规则与隐式依赖。任务状态见 [进度与任务池](progress.md)，取舍见 [决策记录](decisions.md)。

## 产品与不可破坏的契约

- Windows-only WinUI 3 / .NET 8；Windows App SDK 1.6；x64、x86、ARM64 均是交付目标。
- 四页设置界面、托盘、小组件、主/副屏休息窗口、休息预告、阅读标尺、微提醒均有真实入口。
- 蓝光的 Overlay 和 Gamma 是用户可选的两种后端，不是应合并的重复实现；Gamma 恢复每台显示器自己的原始曲线。
- 亮度优先 DDC/CI，软件遮罩仅补充未被硬件调暗的显示器；退出须恢复原始背光。
- `%LOCALAPPDATA%/EyeCare/settings.json` 与 `stats.json` 保持属性名、枚举字符串、默认值和存量数据兼容。`AutoBrightness` 虽无调用方，仍是持久化字段，不能按死代码直接删除。
- 保持 Package.appxmanifest 的 Store Identity / Publisher / PublisherDisplayName、启动任务 ID 与现有发布安全限制。未经授权不提交商店、不推送远端。
- WinUI 主题资源必须具有安全回退；原生句柄须跨位数正确；后台事件进入 UI 前必须调度。

## 依赖图（初始基线 e14f596）

```text
App（组合根、静态服务入口、启动/退出、窗口宿主）
  -> SettingsService -> AppSettings -> 本地 settings.json
  -> FullscreenPauseService / AppBypassService -> Win32 前台检测
  -> FilterOverlayService / GammaRampService / DdcCiService -> Win32 显示器
  -> BreakReminderService -> Timer / GetLastInputInfo
  -> EyeHealthStatsStore -> 本地 stats.json
  -> TrayIconService / GlobalHotkeyService -> 原生消息窗口
  -> DesktopWidgetService -> WidgetWindow
  -> MainWindow -> Pages / BreakWindow -> BreakCompanionWindow
  -> PreBreakToastWindow / MicroNudgeWindow / ReadingRulerWindow

Pages / Windows -> App -> Services
Services 的旧式反向依赖 -> App（过滤器、休息服务、小组件、快捷键）
```

这不是可批准的新循环依赖：现有静态访问已形成 UI / App / Services 的运行期闭环。治理按具体边界逐批切断，不一次引入全局 DI / MVVM 或空转发接口。已迁移的边界见下节。

## 当前权威来源与所有权

| 概念 | 权威位置/所有者 | 写入与消费 |
| --- | --- | --- |
| 设置与场景预设 | `Models/AppSettings.cs` | 页面、托盘、快捷键写设置；SettingsService 通知并防抖保存 |
| 设置持久化 | `Services/SettingsService.cs` | Load 一次；Save 通知立即发生、磁盘写入延后 400ms；退出 SaveImmediate |
| 全屏/应用避让事实 | FullscreenPauseService / AppBypassService | 后台轮询；App 将变化调度到 UI |
| 滤镜策略 | `Services/FilterPlan.cs` | App 组合根按一次设置/环境快照计算；Overlay 与 Gamma 只应用同一计划 |
| 色温时间表 | `Services/DayNightSchedule.cs` | 手动/固定 06–07、17–18 本地时间过渡 |
| Gamma / 遮罩 / 背光资源 | 各自后端服务 | 每个后端只拥有自己的句柄、原值、动画和释放 |
| 工作/休息计数与有效状态 | `BreakReminderService` / `BreakStatusSnapshot` | 1s Timer 推进并发布值快照；概览与小组件消费共享暂停状态；浮窗/托盘仍消费专用倒计时/tooltip 事件 |
| 本地健康统计 | EyeHealthStatsStore | 工作分钟、完成/跳过事件累计；概览只展示 |
| 主窗口与辅助窗口生命周期 | App / MainWindow | App 可重建主窗口；MainWindow 拥有休息窗口与副屏窗口 |
| 小组件实例与刷新 | DesktopWidgetService | SettingsChanged 驱动显示；每秒刷新；窗口拥有 DPI/拖动行为 |
| 主题解析 | `Helpers/ThemeResources.cs` | 统一 WinUI 资源查找及字面颜色回退；局部薄包装待清理 |
| Store/手工发布版本 | Package.appxmanifest；CI 包版本单独生成 | 当前 csproj / 脚本还重复声明版本，任务池单列 |

## 技术方案与保留理由

- **保留两套显示后端**：HDR 兼容性与独占全屏能力不同，合并算法会改变产品语义。
- **保留硬件与软件亮度路径**：能力互补，按显示器降级；不把失败伪装为成功。
- **保留打包/非打包自启动路径**：Store 与 portable 均有真实交付，不能按重复实现删除。
- **保留 Win32 与 WinUI 窗口**：穿透遮罩/标尺与交互式设置的职责不同。
- **无网络业务、身份认证、远端缓存或 API 服务**：本地桌面产品。身份仅指 Store 包身份；凭据仅供 CI 发布。不要引入不需要的服务端层。

## 重复与偏离清单

| 区域 | 已核实的重复/耦合 | 处理方向 |
| --- | --- | --- |
| 滤镜 | 两后端各自读取设置、全屏和避让，覆盖层持有昼夜定时器；硬件由 App 单独决定 | 已完成：`FilterPlan` 由 App 组合根计算，资源后端只应用计划；统一周期刷新 |
| Gamma | 未被调用的 BuildRamp 与生产色温/强度插值重复；生成线性 Ramp 重复循环 | 已完成：纯数学权威实现，删除孤立兼容入口 |
| 休息 | Tick、概览、小组件分别推导暂停；服务内含 UI 字符串 | 已完成：服务生成有效状态值快照；概览/小组件消费状态；原生全屏/idle 事实以委托注入；保留不同展示契约 |
| 亮度开关 | App、FilterPage、OverviewPage 各有 0.999 -> 0.85 规则 | 已完成：显式开关统一调用 `AppSettings.SetBrightnessEnabled`；JSON 加载迁移、场景预设与快捷键数值调节保留独立语义 |
| UI | 两页场景选中样式；主题解析薄包装；BreakPage 不订阅外部设置变化 | 不为一致性创建无意义组件；先处理可验证行为 |
| 托盘 | `WM_COMMAND` 与弹出菜单分别维护命令 switch；RefreshMenu 只有声明 | 已完成：两条入口共用 `TrayIconService.DispatchCommand`；删除无调用方的空方法 |
| 状态/存储 | 共享可变 AppSettings；统计返回可变内部对象；JSON 非原子写入 | 隔离独立问题，先定义线程与兼容契约，不大爆炸重写 |
| 生命周期 | 多个 Timer 与 UI 命令交错；部分退出路径吞异常 | 每个资源有明确 owner；不改变商店交付与窗口焦点策略 |
| 构建 | 有 UI 脚本但 CI 未运行；无领域行为测试 | 无额外包的 .NET 行为测试 + 自动结构边界检查，接入 CI |
| 配置 | csproj / manifest / 本地脚本重复版本；UI/模型范围有差异 | 保留当前输入兼容范围；有分歧的产品范围待确认 |

## 协作规则

1. 修改领域规则先加行为测试；只允许一个权威实现，所有调用方在同批迁移。
2. 优先认领单一所有权区域，避免多个 Agent 同时改 App 组合根。跨区域变更须在任务记录中列出所有消费者。
3. 纯策略不得访问 App、WinUI、存储、P/Invoke、Timer；后端不得自行重算已集中管理的策略。
4. 依赖检查是边界保护，不能替代实际 C# 行为测试、三架构编译或桌面运行验证。
5. 每个批次记录替代方案、Deletion Test、删除旧代码、独立复审、验证证据与剩余风险。
6. 不将尚未执行的 CI、桌面或硬件检查描述为已通过。
