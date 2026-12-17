using System.Runtime.InteropServices;
using System.Windows;
using Windows.UI.ViewManagement;

namespace Halo
{
    static class DesktopGlass
    {
        public static bool IsEnabled()
        {
            if (SystemParameters.HighContrast) return false;
            try { return new UISettings().AdvancedEffectsEnabled; }
            catch (COMException) { return false; }
        }
    }
}
