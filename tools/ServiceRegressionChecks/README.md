# 后台服务回归检查

在仓库根目录运行（需要 .NET 8 SDK）：

```bash
dotnet run --project tools/ServiceRegressionChecks/ServiceRegressionChecks.csproj -c Release
python tools/validate_ui_regressions.py
```

检查程序直接编译应用的过滤、硬件背光和休息计时服务，不引入测试框架或 NuGet 依赖。Win32 显示器接口与 WinUI 调度器由本目录的 `TestPlatform.cs` 替换，不会创建实际遮罩、改变屏幕色彩或调节显示器亮度。

覆盖的回归场景：

- 覆盖层动画使用窗口所属 UI 线程；销毁后的延迟刷新不重建窗口。
- 昼夜定时刷新同步更新 Gamma 色温。
- Gamma 并发重放不会覆盖停用时的原色恢复；销毁后不再激活。
- 硬件背光遵守全屏暂停设置，离开全屏后恢复调暗。
- 关闭自动提醒前后发起的手动休息均能正常结束，状态显示一致。
- 重复应用设置不会增加尚未经过的工作秒数。
- 休息与重置计时不会丢失统计中不足一分钟的工作时长。

这些检查验证生产服务的状态与系统调用边界；实际显示器的 DDC/CI、HDR、显示器热插拔效果，以及 WinUI 窗口行为仍需在 Windows 实机上检查。
