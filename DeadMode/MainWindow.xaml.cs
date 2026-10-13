using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeadMode.Configuration;
using DeadMode.Core;
using DeadMode.Services;

namespace DeadMode;

/// <summary>
/// Main window code-behind. Manages:
/// - DeadModeController lifecycle
/// - Global activation hotkey (Ctrl+Alt+Shift+D) via RegisterHotKey
/// - System tray icon with context menu
/// - Fullscreen black overlay window (visual backup when display wakes briefly)
/// </summary>
public partial class MainWindow : Window
{
    // --- RegisterHotKey P/Invoke ---
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HOTKEY_ID_ACTIVATE = 1;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_SHIFT = 0x0004;
    private const uint VK_D = 0x44;

    // --- Services and controller ---
    private readonly DisplayService _displayService = new();
    private readonly AudioService _audioService = new();
    private readonly InputService _inputService = new();
    private DeadModeController? _controller;

    // --- Tray icon ---
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Windows.Forms.ContextMenuStrip? _trayMenu;

    // --- Fullscreen black overlay ---
    private Window? _overlayWindow;

    // --- State ---
    private bool _isExiting;

    public MainWindow()
    {
        InitializeComponent();

        // Populate timeout combo
        foreach (var (label, _) in AppSettings.TimeoutOptions)
            TimeoutCombo.Items.Add(label);
        TimeoutCombo.SelectedIndex = AppSettings.DefaultTimeoutIndex;

        // Initialize controller
        _controller = new DeadModeController(_displayService, _audioService, _inputService, Dispatcher);
        _controller.StateChanged += OnStateChanged;

        // Set up tray icon
        SetupTrayIcon();

        Loaded += MainWindow_Loaded;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Register global activation hotkey (Ctrl+Alt+Shift+D)
        var hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        hwndSource?.AddHook(WndProc);

        var handle = new WindowInteropHelper(this).Handle;
        if (!RegisterHotKey(handle, HOTKEY_ID_ACTIVATE, MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_D))
        {
            Logger.Error("Failed to register activation hotkey Ctrl+Alt+Shift+D");
        }
    }

    /// <summary>
    /// Handles the WM_HOTKEY message for the activation hotkey.
    /// </summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID_ACTIVATE)
        {
            ActivateDeadMode();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // --- Button handlers ---

    private void ActivateButton_Click(object sender, RoutedEventArgs e) => ActivateDeadMode();

    private void RestoreButton_Click(object sender, RoutedEventArgs e) => RestoreNormal();

    // --- Core operations ---

    private void ActivateDeadMode()
    {
        if (_controller == null || _controller.IsActive) return;

        int selectedIndex = TimeoutCombo.SelectedIndex;
        if (selectedIndex < 0 || selectedIndex >= AppSettings.TimeoutOptions.Length)
            selectedIndex = AppSettings.DefaultTimeoutIndex;

        int timeoutSeconds = AppSettings.TimeoutOptions[selectedIndex].Seconds;

        // Show the fullscreen black overlay BEFORE activating (so the screen goes black immediately)
        ShowOverlay();

        // Hide the main window
        Hide();

        // Unregister the activation hotkey (not needed during DeadMode, and the hook handles recovery)
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HOTKEY_ID_ACTIVATE);
        }
        catch { }

        _controller.Activate(timeoutSeconds);
    }

    private void RestoreNormal()
    {
        _controller?.Restore();
    }

    private void OnStateChanged(bool isActive)
    {
        // This may be called from any thread — marshal to UI thread
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnStateChanged(isActive));
            return;
        }

        if (isActive)
        {
            StatusIndicator.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x8B, 0xA8));
            StatusText.Text = "Dead Mode";
            UpdateTrayMenuState(true);
        }
        else
        {
            // Restore UI
            HideOverlay();

            StatusIndicator.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));
            StatusText.Text = "Normal";
            UpdateTrayMenuState(false);

            // Re-register activation hotkey
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                RegisterHotKey(handle, HOTKEY_ID_ACTIVATE, MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_D);
            }
            catch { }

            // Show the main window again
            Show();
            Activate();
        }
    }

    // --- Fullscreen black overlay ---

    private void ShowOverlay()
    {
        if (_overlayWindow != null) return;

        _overlayWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = false,
            Background = System.Windows.Media.Brushes.Black,
            Topmost = true,
            ShowInTaskbar = false,
            WindowState = WindowState.Maximized,
            ResizeMode = ResizeMode.NoResize,
            Title = "" // No title
        };
        _overlayWindow.Show();
    }

    private void HideOverlay()
    {
        if (_overlayWindow != null)
        {
            _overlayWindow.Close();
            _overlayWindow = null;
        }
    }

    // --- System Tray ---

    private void SetupTrayIcon()
    {
        _trayMenu = new System.Windows.Forms.ContextMenuStrip();
        _trayMenu.Items.Add("Enter Dead Mode", null, (_, _) => Dispatcher.BeginInvoke(ActivateDeadMode));
        _trayMenu.Items.Add("Restore", null, (_, _) => Dispatcher.BeginInvoke(RestoreNormal));
        _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        // Timeout submenu
        var timeoutMenu = new System.Windows.Forms.ToolStripMenuItem("Set Timeout");
        foreach (var (label, _) in AppSettings.TimeoutOptions)
        {
            int index = timeoutMenu.DropDownItems.Count;
            timeoutMenu.DropDownItems.Add(label, null, (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (index < TimeoutCombo.Items.Count)
                        TimeoutCombo.SelectedIndex = index;
                });
            });
        }
        _trayMenu.Items.Add(timeoutMenu);
        _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _trayMenu.Items.Add("Exit", null, (_, _) => Dispatcher.BeginInvoke(ExitApplication));

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "DeadMode",
            Icon = CreateSimpleIcon(),
            ContextMenuStrip = _trayMenu,
            Visible = true
        };

        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void UpdateTrayMenuState(bool isActive)
    {
        if (_trayMenu == null || _trayMenu.Items.Count < 2) return;
        _trayMenu.Items[0].Enabled = !isActive; // Enter Dead Mode
        _trayMenu.Items[1].Enabled = isActive;  // Restore
    }

    /// <summary>
    /// Creates a simple 16x16 icon programmatically (avoids needing an .ico file).
    /// </summary>
    private static System.Drawing.Icon CreateSimpleIcon()
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(System.Drawing.Color.FromArgb(30, 30, 46));
        g.FillEllipse(new SolidBrush(System.Drawing.Color.FromArgb(166, 227, 161)), 2, 2, 12, 12);
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    // --- Window lifecycle ---

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!_isExiting)
        {
            // Minimize to tray instead of closing
            e.Cancel = true;
            Hide();
            return;
        }

        // Actually exiting — clean up
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HOTKEY_ID_ACTIVATE);
        }
        catch { }

        _controller?.Dispose();
        _controller = null;

        _trayIcon?.Dispose();
        _trayIcon = null;

        HideOverlay();
    }

    private void ExitApplication()
    {
        if (_controller?.IsActive == true)
        {
            _controller.Restore();
        }

        _isExiting = true;
        _trayIcon?.Dispose();
        _trayIcon = null;
        HideOverlay();
        System.Windows.Application.Current.Shutdown();
    }
}
