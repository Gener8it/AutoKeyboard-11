using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace WinUITest
{
    public sealed partial class MainWindow : Window
    {
        // WinAPI: ввод клавиш
        [DllImport("user32.dll", SetLastError = true)]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const uint KEYEVENTF_KEYUP = 0x0002;

        // WinAPI: глобальный хоткей + WndProc
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int GWL_WNDPROC = -4;
        private const int WM_HOTKEY = 0x0312;

        private const int HOTKEY_ID = 1;                  // F8
        private const int HOTKEY_TOGGLE_OVERLAY = 2;      // F7
        private const int SW_MINIMIZE = 6;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private IntPtr _oldWndProc;
        private WndProcDelegate _newWndProc;

        // состояние автокликера
        private DispatcherTimer _timer;
        private int _remainingPresses;
        private bool _isRunning;
        private byte _currentVk;
        private bool _holdMode;
        private long _totalClicks;

        private AppWindow _appWindow;
        private IntPtr _hwnd;

        private OverlayWindow _overlayWindow;

        public MainWindow()
        {
            this.InitializeComponent();

            // HWND и AppWindow
            _hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);
            _appWindow.Title = "AutoKeyboard 11";
            _appWindow.Resize(new SizeInt32(640, 400));

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;

                // если SetBorderAndTitleBar есть в этой версии SDK – уберём системный бордер и титлбар
                var mi = typeof(OverlappedPresenter).GetMethod("SetBorderAndTitleBar");
                if (mi != null)
                    mi.Invoke(presenter, new object[] { false, false });
            }

            // системный кастомный titlebar
            this.ExtendsContentIntoTitleBar = true;
            this.SetTitleBar(TitleBar);

            // Backdrop: Acrylic / Mica
            if (DesktopAcrylicController.IsSupported())
            {
                this.SystemBackdrop = new DesktopAcrylicBackdrop();
            }
            else if (MicaController.IsSupported())
            {
                this.SystemBackdrop = new MicaBackdrop();
            }

            // Клавиши
            KeyCombo.ItemsSource = GetKeyItems();
            KeyCombo.SelectedIndex = 0;
            KeyCombo.SelectionChanged += (_, __) => UpdateOverlay();

            HoldCheck.Checked += (_, __) => UpdateOverlay();
            HoldCheck.Unchecked += (_, __) => UpdateOverlay();

            // Таймер
            _timer = new DispatcherTimer();
            _timer.Tick += Timer_Tick;

            // Hook WndProc
            _newWndProc = CustomWndProc;
            _oldWndProc = SetWindowLongPtr(_hwnd, GWL_WNDPROC,
                Marshal.GetFunctionPointerForDelegate(_newWndProc));

            // Глобальные хоткеи:
            // F8 — старт/стоп автокликера
            RegisterHotKey(_hwnd, HOTKEY_ID, 0, (uint)VirtualKey.F8);

            // F7 — вкл/выкл оверлея
            RegisterHotKey(_hwnd, HOTKEY_TOGGLE_OVERLAY, 0, (uint)VirtualKey.F7);

            this.Closed += MainWindow_Closed;

            AnimateEntrance();
        }

        // Лёгкая анимация кнопки Start при старте/стопе
        private void AnimateStartButton(bool isStarting)
        {
            if (StartButton == null)
                return;

            var visual = ElementCompositionPreview.GetElementVisual(StartButton);
            var compositor = visual.Compositor;

            // Центр анимации — центр кнопки
            visual.CenterPoint = new Vector3(
                (float)StartButton.ActualWidth / 2f,
                (float)StartButton.ActualHeight / 2f,
                0f);

            var scaleAnimation = compositor.CreateVector3KeyFrameAnimation();

            scaleAnimation.InsertKeyFrame(0f, new Vector3(1f, 1f, 1f));
            scaleAnimation.InsertKeyFrame(0.4f, isStarting
                ? new Vector3(1.06f, 1.06f, 1f)   // чуть увеличиваем при старте
                : new Vector3(0.96f, 0.96f, 1f)); // чуть сжимаем при стопе
            scaleAnimation.InsertKeyFrame(1f, new Vector3(1f, 1f, 1f));

            scaleAnimation.Duration = TimeSpan.FromMilliseconds(220);

            visual.StartAnimation("Scale", scaleAnimation);
        }

        private void MainWindow_Closed(object sender, WindowEventArgs e)
        {
            UnregisterHotKey(_hwnd, HOTKEY_ID);
            UnregisterHotKey(_hwnd, HOTKEY_TOGGLE_OVERLAY);

            if (_oldWndProc != IntPtr.Zero)
            {
                SetWindowLongPtr(_hwnd, GWL_WNDPROC, _oldWndProc);
            }

            _overlayWindow?.Close();
        }

        private IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();

                // F8 — старт/стоп автокликера
                if (id == HOTKEY_ID)
                {
                    this.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isRunning)
                            StopAutoclicker();
                        else
                            StartAutoclicker();
                    });
                }
                // F7 — вкл/выкл оверлея
                else if (id == HOTKEY_TOGGLE_OVERLAY)
                {
                    this.DispatcherQueue.TryEnqueue(() =>
                    {
                        // если чекбокс OverlayCheck ещё есть —
                        // просто инвертируем, чтобы всё было синхронно
                        if (OverlayCheck != null)
                        {
                            OverlayCheck.IsChecked = !(OverlayCheck.IsChecked == true);
                        }
                        else
                        {
                            // если чекбокса нет — напрямую включаем/выключаем окно
                            if (_overlayWindow == null)
                            {
                                _overlayWindow = new OverlayWindow();
                                _overlayWindow.Activate();
                                UpdateOverlay();
                            }
                            else
                            {
                                _overlayWindow.Close();
                                _overlayWindow = null;
                            }
                        }
                    });
                }
            }

            return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
        }

        // список клавиш
        private List<KeyItem> GetKeyItems()
        {
            var list = new List<KeyItem>
            {
                new KeyItem("Space",       0x20),
                new KeyItem("Enter",       0x0D),
                new KeyItem("Escape",      0x1B),
                new KeyItem("Tab",         0x09),
                new KeyItem("Backspace",   0x08),

                new KeyItem("Left Ctrl",   0xA2),
                new KeyItem("Right Ctrl",  0xA3),
                new KeyItem("Left Shift",  0xA0),
                new KeyItem("Right Shift", 0xA1),
                new KeyItem("Left Alt",    0xA4),
                new KeyItem("Right Alt",   0xA5),

                new KeyItem("F1",  0x70),
                new KeyItem("F2",  0x71),
                new KeyItem("F3",  0x72),
                new KeyItem("F4",  0x73),
                new KeyItem("F5",  0x74),
                new KeyItem("F6",  0x75),
                new KeyItem("F7",  0x76),
                new KeyItem("F8",  0x77),
                new KeyItem("F9",  0x78),
                new KeyItem("F10", 0x79),
                new KeyItem("F11", 0x7A),
                new KeyItem("F12", 0x7B),

                new KeyItem("Left Arrow",  0x25),
                new KeyItem("Up Arrow",    0x26),
                new KeyItem("Right Arrow", 0x27),
                new KeyItem("Down Arrow",  0x28),

                new KeyItem("0", 0x30),
                new KeyItem("1", 0x31),
                new KeyItem("2", 0x32),
                new KeyItem("3", 0x33),
                new KeyItem("4", 0x34),
                new KeyItem("5", 0x35),
                new KeyItem("6", 0x36),
                new KeyItem("7", 0x37),
                new KeyItem("8", 0x38),
                new KeyItem("9", 0x39),
            };

            // A–Z
            for (byte vk = 0x41; vk <= 0x5A; vk++)
            {
                char c = (char)vk;
                list.Add(new KeyItem(c.ToString(), vk));
            }

            return list;
        }

        // автокликер

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            StartAutoclicker();
        }

        private void StartAutoclicker()
        {
            if (_isRunning)
                return;

            var selected = KeyCombo.SelectedItem as KeyItem;
            if (selected == null)
            {
                ShowDialog("Select a key.");
                return;
            }

            if (!int.TryParse(IntervalText.Text, out int intervalMs) || intervalMs <= 0)
            {
                ShowDialog("Interval must be a positive number (ms).");
                return;
            }

            int count = 0;
            if (!string.IsNullOrWhiteSpace(CountText.Text))
            {
                int.TryParse(CountText.Text, out count);
            }

            _currentVk = selected.VirtualKey;
            _holdMode = HoldCheck.IsChecked == true;

            if (_holdMode)
            {
                // Зажимаем клавишу до Stop
                SendKeyDown(_currentVk);
                _isRunning = true;
                StartButton.IsEnabled = false;
                StopButton.IsEnabled = true;
                _timer.Stop();
            }
            else
            {
                _remainingPresses = (count <= 0) ? int.MaxValue : count;
                _timer.Interval = TimeSpan.FromMilliseconds(intervalMs);
                _timer.Start();

                _isRunning = true;
                StartButton.IsEnabled = false;
                StopButton.IsEnabled = true;
            }

            // лёгкая анимация старта
            AnimateStartButton(true);

            UpdateOverlay();
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            StopAutoclicker();
        }

        private void Timer_Tick(object sender, object e)
        {
            if (!_isRunning)
                return;

            if (_remainingPresses <= 0)
            {
                StopAutoclicker();
                return;
            }

            SendKeyPress(_currentVk);
            _remainingPresses--;
        }

        private void StopAutoclicker()
        {
            if (!_isRunning)
                return;

            _timer.Stop();

            if (_holdMode)
            {
                SendKeyUp(_currentVk);
            }

            _isRunning = false;
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;

            // лёгкая анимация остановки
            AnimateStartButton(false);

            UpdateOverlay();
        }

        private void SendKeyPress(byte vk)
        {
            SendKeyDown(vk);
            SendKeyUp(vk);

            _totalClicks++;
            if (TotalClicksText != null)
            {
                TotalClicksText.Text = _totalClicks.ToString();
            }

            UpdateOverlay();
        }

        private void SendKeyDown(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
        }

        private void SendKeyUp(byte vk)
        {
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private async void ShowDialog(string message)
        {
            var dialog = new ContentDialog
            {
                Title = "AutoKeyboard 11",
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = this.Content.XamlRoot
            };
            await dialog.ShowAsync();
        }

        // --- Overlay ---

        private void OverlayCheck_Checked(object sender, RoutedEventArgs e)
        {
            if (_overlayWindow == null)
            {
                _overlayWindow = new OverlayWindow();
            }

            _overlayWindow.Activate();
            UpdateOverlay();
        }

        private void OverlayCheck_Unchecked(object sender, RoutedEventArgs e)
        {
            _overlayWindow?.Close();
            _overlayWindow = null;
        }

        private void UpdateOverlay()
        {
            if (_overlayWindow == null || OverlayCheck.IsChecked != true)
                return;

            var selected = KeyCombo.SelectedItem as KeyItem;
            string keyName = selected?.Name ?? "-";

            bool hold = HoldCheck.IsChecked == true;

            _overlayWindow.UpdateOverlay(
                keyName,
                _totalClicks,
                hold,
                "F8",
                _isRunning);
        }

        // --- Кнопки окна ---

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            ShowWindow(_hwnd, SW_MINIMIZE);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        // --- Анимация входа ---

        private void AnimateEntrance()
        {
            var visual = ElementCompositionPreview.GetElementVisual(RootBorder);
            var compositor = visual.Compositor;

            visual.Opacity = 0f;
            visual.Offset = new Vector3(0, 24, 0);

            var opacityAnimation = compositor.CreateScalarKeyFrameAnimation();
            opacityAnimation.InsertKeyFrame(0f, 0f);
            opacityAnimation.InsertKeyFrame(1f, 1f);
            opacityAnimation.Duration = TimeSpan.FromMilliseconds(350);

            var offsetAnimation = compositor.CreateVector3KeyFrameAnimation();
            offsetAnimation.InsertKeyFrame(0f, new Vector3(0, 24, 0));
            offsetAnimation.InsertKeyFrame(1f, new Vector3(0, 0, 0));
            offsetAnimation.Duration = TimeSpan.FromMilliseconds(350);

            visual.StartAnimation("Opacity", opacityAnimation);
            visual.StartAnimation("Offset", offsetAnimation);
        }
    }

    public class KeyItem
    {
        public string Name { get; }
        public byte VirtualKey { get; }

        public KeyItem(string name, byte vk)
        {
            Name = name;
            VirtualKey = vk;
        }
    }
}
