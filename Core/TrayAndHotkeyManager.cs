using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Zashik.Core;

public sealed class TrayAndHotkeyManager : NativeWindow, IDisposable
{
    private const int HOTKEY_ID = 9001;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint VK_END = 0x23;
    private const uint VK_F11 = 0x7A;
    private const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly NotifyIcon _trayIcon;
    private Icon? _currentIcon;
    private readonly Action _onOpen;
    private readonly Action _onEmergencyRestore;
    private readonly Action _onExit;

    public bool HotkeyRegistered { get; }
    public string ActiveHotkeyName { get; } = "Unavailable";

    public TrayAndHotkeyManager(Action onOpen, Action onEmergencyRestore, Action onExit)
    {
        _onOpen = onOpen;
        _onEmergencyRestore = onEmergencyRestore;
        _onExit = onExit;

        CreateHandle(new CreateParams());

        var candidates = new (uint Mod, uint Key, string Label)[]
        {
            (MOD_CONTROL | MOD_ALT, VK_END, "Ctrl+Alt+End"),
            (MOD_CONTROL | MOD_SHIFT, VK_F11, "Ctrl+Shift+F11"),
            (MOD_CONTROL | MOD_ALT, VK_F11, "Ctrl+Alt+F11")
        };

        foreach (var c in candidates)
        {
            if (RegisterHotKey(Handle, HOTKEY_ID, c.Mod, c.Key))
            {
                HotkeyRegistered = true;
                ActiveHotkeyName = c.Label;
                break;
            }
        }

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Zashik", null, (_, _) => _onOpen());
        menu.Items.Add($"Emergency Restore ({ActiveHotkeyName})", null, (_, _) => _onEmergencyRestore());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Zashik", null, (_, _) => _onExit());

        _currentIcon = IconFactory.CreateTrayIcon("Normal");

        _trayIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = "Zashik - Gaming Session Switcher",
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.DoubleClick += (_, _) => _onOpen();
    }

    public void UpdateModeIcon(string mode)
    {
        try
        {
            var next = IconFactory.CreateTrayIcon(mode);
            var old = _currentIcon;
            _currentIcon = next;
            _trayIcon.Icon = next;
            _trayIcon.Text = $"Zashik ({mode})";
            old?.Dispose();
        }
        catch { }
    }

    public void ShowToast(string title, string message)
    {
        _trayIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
        {
            _onEmergencyRestore();
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            UnregisterHotKey(Handle, HOTKEY_ID);
            DestroyHandle();
        }
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _currentIcon?.Dispose();
        _currentIcon = null;
    }
}
