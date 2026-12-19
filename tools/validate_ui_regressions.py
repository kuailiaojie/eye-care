import re
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EYE = ROOT / "EyeCare"
XAML_NS = "{http://schemas.microsoft.com/winfx/2006/xaml}"
XAML_EVENTS = {
    "Click", "Toggled", "ValueChanged", "SelectionChanged",
    "PointerPressed", "PointerEntered", "PointerExited", "DoubleTapped",
}


def require(text: str, needle: str, label: str) -> None:
    if needle not in text:
        raise AssertionError(f"{label}: missing {needle!r}")


def local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def validate_xaml_consistency() -> None:
    """静态核对 XAML 资源 / 事件处理器与 C# 代码的一致性。"""
    app_xaml_path = EYE / "App.xaml"
    app_text = app_xaml_path.read_text(encoding="utf-8")
    defined_keys = set(re.findall(r'x:Key="(EyeCare[A-Za-z0-9_]+)"', app_text))

    # 浅色 / 深色 / 高对比度主题必须提供同一套自定义设计令牌。
    app_root = ET.fromstring(app_text)
    theme_keys: dict[str, set[str]] = {}
    for element in app_root.iter():
        if local_name(element.tag) != "ResourceDictionary":
            continue
        key = element.attrib.get(XAML_NS + "Key")
        if key in {"Light", "Dark", "HighContrast"}:
            theme_keys[key] = {child.attrib[XAML_NS + "Key"] for child in element if XAML_NS + "Key" in child.attrib}
    if set(theme_keys) != {"Light", "Dark", "HighContrast"}:
        raise AssertionError("App.xaml: Light / Dark / HighContrast theme dictionaries are required")
    baseline = theme_keys["Light"]
    for key in ("Dark", "HighContrast"):
        if theme_keys[key] != baseline:
            missing = sorted(baseline - theme_keys[key])
            extra = sorted(theme_keys[key] - baseline)
            raise AssertionError(f"App.xaml: {key} theme resource mismatch (missing={missing}, extra={extra})")

    xaml_files = sorted(EYE.glob("*.xaml")) + sorted((EYE / "Pages").glob("*.xaml"))
    for xaml_path in xaml_files:
        text = xaml_path.read_text(encoding="utf-8")
        for resource_key in re.findall(r"\{(?:Static|Theme)Resource\s+(EyeCare[A-Za-z0-9_]+)\}", text):
            if resource_key not in defined_keys:
                raise AssertionError(f"{xaml_path.name}: undefined resource {resource_key!r}")

        code_path = xaml_path.with_suffix(xaml_path.suffix + ".cs")
        if not code_path.exists():
            continue
        code = code_path.read_text(encoding="utf-8")
        root = ET.fromstring(text)
        for element in root.iter():
            for attribute, handler in element.attrib.items():
                if attribute in XAML_EVENTS and not re.search(rf"\b{re.escape(handler)}\s*\(", code):
                    raise AssertionError(f"{xaml_path.name}: event handler {handler!r} missing in {code_path.name}")


def main() -> None:
    validate_xaml_consistency()
    filter_cs = (EYE / "Pages" / "FilterPage.xaml.cs").read_text(encoding="utf-8")
    settings_cs = (EYE / "Models" / "AppSettings.cs").read_text(encoding="utf-8")

    # Every value-changed handler must be inert while XAML is initializing.
    for handler in (
        "TempSlider_ValueChanged",
        "StrengthSlider_ValueChanged",
        "BrightnessSlider_ValueChanged",
        "DayTempSlider_ValueChanged",
        "NightTempSlider_ValueChanged",
    ):
        start = filter_cs.index(f"private void {handler}")
        end = filter_cs.find("\n    private void ", start + 1)
        body = filter_cs[start:] if end < 0 else filter_cs[start:end]
        require(body, "if (_loading) return;", handler)

    # Toggled handlers must also be inert while XAML is initializing.
    for handler in (
        "BlueLightSwitch_Toggled",
        "BrightnessSwitch_Toggled",
        "DayNightSwitch_Toggled",
        "FullscreenPauseSwitch_Toggled",
        "FilterModeSelector_SelectionChanged",
    ):
        start = filter_cs.index(f"private void {handler}")
        end = filter_cs.find("\n    private void ", start + 1)
        body = filter_cs[start:] if end < 0 else filter_cs[start:end]
        require(body, "if (_loading) return;", handler)

    # A newly enabled brightness filter must have a visible non-100% default.
    require(settings_cs, "Brightness { get; set; } = 0.85", "brightness default")

    # 显式开关统一调用模型行为；JSON 加载和快捷键调节保留独立语义。
    for file, handler in (
        (EYE / "App.xaml.cs", "ToggleBrightnessFromTray"),
        (EYE / "Pages" / "OverviewPage.xaml.cs", "BrightnessToggle_Toggled"),
        (EYE / "Pages" / "FilterPage.xaml.cs", "BrightnessSwitch_Toggled"),
    ):
        source = file.read_text(encoding="utf-8")
        start = source.index(f"void {handler}(")
        end = source.find("\n    private ", start + 1)
        body = source[start:] if end < 0 else source[start:end]
        require(body, ".SetBrightnessEnabled(", handler)
        for duplicate in ("BrightnessEnabled =", "0.999", "0.85"):
            if duplicate in body:
                raise AssertionError(f"{handler}: duplicated brightness toggle policy {duplicate!r}")
    require(filter_cs, "App.Settings.Data.SetBrightnessEnabled(BrightnessSwitch.IsOn);\n        SyncUiFromSettings();", "brightness UI sync")

    # All pages must center their bounded content rather than pinning it left.
    for page in ("OverviewPage", "FilterPage", "BreakPage", "SettingsPage"):
        xaml = (EYE / "Pages" / f"{page}.xaml").read_text(encoding="utf-8")
        require(xaml, 'HorizontalAlignment="Center"', page)
        content_region = xaml.split("<ScrollViewer", 1)[1].split("</ScrollViewer>", 1)[0]
        content_tag = content_region.split("<StackPanel", 1)[1].split(">", 1)[0]
        if 'HorizontalAlignment="Left"' in content_tag:
            raise AssertionError(f"{page}: page content is still left-aligned")

    print("UI regression checks passed")


if __name__ == "__main__":
    main()
