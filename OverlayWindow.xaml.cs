using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System;
using System.Runtime.InteropServices;
using Windows.Graphics;
using WinRT.Interop;

namespace WinUITest
{
    public sealed partial class OverlayWindow : Window
    {
        private IntPtr _hwnd;
        private AppWindow _appWindow;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_FRAMECHANGED = 0x0020;

        public OverlayWindow()
        {
            this.InitializeComponent();

            _hwnd = WindowNative.GetWindowHandle(this);
            var winId = Win32Interop.GetWindowIdFromWindow(_hwnd);
            _appWindow = AppWindow.GetFromWindowId(winId);

            _appWindow.Title = "AutoKeyboard 11 Overlay";

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;

                // Самое важное: убираем системный бордер и титульник
                var mi = typeof(OverlappedPresenter).GetMethod("SetBorderAndTitleBar");
                if (mi != null)
                {
                    mi.Invoke(presenter, new object[] { false, false });
                }
            }

            // Компактное размер оверлея
            _appWindow.Resize(new SizeInt32(280, 170));

            // Фиксируем в правом верхнем углу и делаем topmost
            PositionTopRight();
        }


        private void PositionTopRight()
        {
            int screenW = GetSystemMetrics(0); // SM_CXSCREEN
            int screenH = GetSystemMetrics(1); // SM_CYSCREEN

            int width = 320;
            int height = 140;

            int x = screenW - width - 40;
            int y = 40;

            SetWindowPos(
                _hwnd,
                HWND_TOPMOST,
                x, y,
                width, height,
                SWP_NOOWNERZORDER | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        }

        public void UpdateOverlay(string keyName, long clicks, bool holdMode, string hotkey, bool isRunning)
        {
            OverlayTitle.Text = $"AutoKeyboard 11 @ {keyName}";
            OverlayClicks.Text = $"Clicks: {clicks}";
            OverlayHold.Text = $"Hold mode? [{(holdMode ? "Yes" : "No")}]";
            OverlayHotkey.Text = $"Start/Stop ({hotkey})";

            OverlayTitle.Opacity = isRunning ? 1.0 : 0.7;
        }
    }
}
