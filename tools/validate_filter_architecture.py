from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EYE = ROOT / "EyeCare"


def require_contains(text: str, token: str, label: str) -> None:
    if token not in text:
        raise AssertionError(f"{label}: missing {token!r}")


def require_absent(text: str, token: str, label: str) -> None:
    if token in text:
        raise AssertionError(f"{label}: forbidden dependency or duplicate implementation {token!r}")


def main() -> None:
    app = (EYE / "App.xaml.cs").read_text(encoding="utf-8")
    overlay = (EYE / "Services" / "FilterOverlayService.cs").read_text(encoding="utf-8")
    gamma = (EYE / "Services" / "GammaRampService.cs").read_text(encoding="utf-8")
    ddc = (EYE / "Services" / "DdcCiService.cs").read_text(encoding="utf-8")
    plan = (EYE / "Services" / "FilterPlan.cs").read_text(encoding="utf-8")
    curve = (EYE / "Services" / "GammaRampCurve.cs").read_text(encoding="utf-8")
    test_project = (ROOT / "tests" / "EyeCare.BehaviorTests" / "EyeCare.BehaviorTests.csproj").read_text(encoding="utf-8")

    # The composition root computes once and hands the same value to both backends.
    require_contains(app, "Services.FilterPlan.Create(settings", "composition root")
    require_contains(app, "FilterOverlay?.ApplyPlan(plan", "composition root")
    require_contains(app, "GammaRamp?.ApplyPlan(plan)", "composition root")
    require_contains(app, "ApplyFilters(applyHardwareBrightness: false)", "day/night refresh")
    require_contains(app, "ApplyFilters();", "display-change refresh")

    # Renderers own native lifetime and animation only; policy/global access stays outside.
    for label, source in (("overlay backend", overlay), ("gamma backend", gamma)):
        for token in ("App.", "SettingsService", "ApplySettings(", "DayNightSchedule.", "GetTemperatureMultipliers"):
            require_absent(source, token, label)
    require_absent(overlay, "ColorTemperatureFactor", "overlay backend")
    for token in ("BuildRampForDisplay", "BuildRamp(", "GenerateLinearRamp", "GetTemperatureMultipliers"):
        require_absent(gamma, token, "gamma backend")
    require_absent(ddc, "SettingsService", "DDC/CI backend")
    require_absent(ddc, "_settings", "DDC/CI backend")

    # Pure production modules cannot regain runtime, UI, IO or native dependencies.
    for label, source in (("filter plan", plan), ("gamma curve", curve)):
        for token in ("App.", "DispatcherQueue", "SettingsService", "System.IO", "System.Threading", "NativeMethods"):
            require_absent(source, token, label)

    # The behavior executable links production sources directly, with no optional missing-file path.
    require_contains(test_project, 'Compile Include="../../EyeCare/Services/FilterPlan.cs"', "behavior test project")
    require_contains(test_project, 'Compile Include="../../EyeCare/Services/GammaRampCurve.cs"', "behavior test project")
    require_absent(test_project, "Condition=", "behavior test project")

    print("Filter architecture checks passed")


if __name__ == "__main__":
    main()
