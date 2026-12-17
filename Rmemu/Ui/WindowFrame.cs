using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>
    /// Win11 现代窗口外壳（DWM）：圆角、细主题边框、深色模式。
    /// 取代 Win32 默认的方角 + 亮灰边框外观，主窗体与全部对话框统一走这里。
    /// </summary>
    internal static class WindowFrame
    {
        internal const int UseImmersiveDarkMode = 20;
        internal const int CornerPreference = 33;
        internal const int BorderColor = 34;
        internal const int CornerRound = 2;
        internal const int CornerDoNotRound = 1;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>应用主题外观；Windows 10（不支持这些属性）会安静失败，由自绘边框兜底。</summary>
        internal static void Apply(IntPtr handle)
        {
            if(handle == IntPtr.Zero) return;
            try
            {
                int dark = FluentTheme.IsDark ? 1 : 0;
                if(DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
                int corner = SystemInformation.HighContrast ? CornerDoNotRound : CornerRound;
                DwmSetWindowAttribute(handle, CornerPreference, ref corner, sizeof(int));
                Color border = FluentTheme.Border;
                int color = border.R | (border.G << 8) | (border.B << 16); // COLORREF: 0x00BBGGRR
                DwmSetWindowAttribute(handle, BorderColor, ref color, sizeof(int));
            }
            catch(DllNotFoundException) { }
            catch(EntryPointNotFoundException) { }
        }

        /// <summary>弹出菜单等无边框小窗：圆角 + 深色模式。</summary>
        internal static void ApplyPopup(IntPtr handle)
        {
            if(handle == IntPtr.Zero) return;
            try
            {
                int dark = FluentTheme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
                int corner = SystemInformation.HighContrast ? CornerDoNotRound : CornerRound;
                DwmSetWindowAttribute(handle, CornerPreference, ref corner, sizeof(int));
            }
            catch(DllNotFoundException) { }
            catch(EntryPointNotFoundException) { }
        }
    }
}
