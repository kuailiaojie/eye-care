from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EYE = ROOT / "EyeCare"


def require_contains(text: str, token: str, label: str) -> None:
    if token not in text:
        raise AssertionError(f"{label}: missing {token!r}")


def require_absent(text: str, token: str, label: str) -> None:
    if token in text:
        raise AssertionError(f"{label}: forbidden duplicate or legacy API {token!r}")


def main() -> None:
    app = (EYE / "App.xaml.cs").read_text(encoding="utf-8")
    reminder = (EYE / "Services" / "BreakReminderService.cs").read_text(encoding="utf-8")
    snapshot = (EYE / "Services" / "BreakStatusSnapshot.cs").read_text(encoding="utf-8")
    overview = (EYE / "Pages" / "OverviewPage.xaml.cs").read_text(encoding="utf-8")
    widget_service = (EYE / "Services" / "DesktopWidgetService.cs").read_text(encoding="utf-8")
    widget_window = (EYE / "WidgetWindow.xaml.cs").read_text(encoding="utf-8")
    test_project = (ROOT / "tests" / "EyeCare.BehaviorTests" / "EyeCare.BehaviorTests.csproj").read_text(encoding="utf-8")

    # The service owns environment facts and emits one immutable domain snapshot.
    require_contains(reminder, "event Action<BreakStatusSnapshot>? StatusChanged", "break service")
    require_contains(reminder, "BreakStatusSnapshot.Create", "break service")
    require_contains(reminder, "Func<bool> fullscreenActive", "break service")
    require_contains(reminder, "Func<bool>? userAway = null", "break service")
    require_absent(reminder, "GetCurrentStatus", "break service")
    require_absent(reminder, "App.FullscreenPause", "break service")
    require_absent(reminder, "StatusChanged?.Invoke();", "break service")

    # The pure snapshot contains state and facts, not UI or runtime dependencies.
    for token in ("Microsoft.UI", "DispatcherQueue", "System.IO", "System.Threading", "App."):
        require_absent(snapshot, token, "break snapshot")
    require_contains(snapshot, "bool IsOnBreak", "break snapshot")
    require_contains(snapshot, "BreakRunState State", "break snapshot")

    # Both displays consume the published snapshot and no longer derive pause facts.
    require_contains(overview, "StatusChanged += OnBreakStatusChanged", "overview")
    require_contains(overview, "StatusChanged -= OnBreakStatusChanged", "overview")
    require_contains(overview, "GetStatusSnapshot()", "overview")
    require_contains(overview, "status.ProgressPercent", "overview")
    for token in ("GetCurrentStatus", "WorkTick +=", "WorkTick -=", "pausedFullscreen", "userAway"):
        require_absent(overview, token, "overview")

    require_contains(widget_service, "GetStatusSnapshot()", "widget service")
    for token in ("FullscreenPause", "IsUserAway", "pausedFullscreen", "userAway"):
        require_absent(widget_service, token, "widget service")
    require_contains(widget_window, "Update(BreakStatusSnapshot status, bool blueLightEnabled)", "widget window")
    require_contains(widget_window, "status.IsOnBreak", "widget window")
    require_contains(widget_window, "status.State", "widget window")
    require_contains(widget_window, "status.ProgressPercent", "widget window")
    require_absent(widget_window, "Update(int elapsedSeconds", "widget window")

    # The executable links the service and its storage dependency, so integration behavior is compiled.
    for source in ("BreakStatusSnapshot.cs", "BreakReminderService.cs", "SettingsService.cs"):
        require_contains(test_project, f'Compile Include="../../EyeCare/Services/{source}"', "behavior test project")

    print("Break architecture checks passed")


if __name__ == "__main__":
    main()
