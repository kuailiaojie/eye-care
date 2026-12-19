using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace EyeCare.Helpers;

/// <summary>
/// 窗口外观辅助：在支持的系统上启用 Mica / Desktop Acrylic 背景，
/// 不支持时保持透明回退，由页面主题色兜底，避免启动异常。
/// </summary>
internal static class WindowAppearance
{
    public static bool ApplyModernBackdrop(Window window)
    {
        try
        {
            if (MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop();
                return true;
            }
            if (DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
                return true;
            }
        }
        catch
        {
            // 系统版本或合成器不支持时静默回退，不影响窗口功能。
        }
        return false;
    }
}
