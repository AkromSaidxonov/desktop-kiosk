using System.Runtime.InteropServices;

namespace Kiosk.Shell;

/// <summary>
/// Administratorning sichqoncha va klaviatura hodisalarini shu sessiyada bajaradi (SendInput).
/// Oyna oddiy foydalanuvchi huquqida ishlagani uchun administrator huquqidagi oynalarni boshqara olmaydi.
/// </summary>
internal sealed class InputInjector : IInputSink
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseWheel = 0x0800;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;

    // Tugma raqami brauzerdagi kabi: 0 chap, 1 o'rta, 2 o'ng. (bosish, qo'yib yuborish)
    private static readonly (uint Down, uint Up)[] Buttons = { (0x0002, 0x0004), (0x0020, 0x0040), (0x0008, 0x0010) };

    // Skan kodi "kengaytirilgan" bo'lgan tugmalar: strelkalar, Insert/Delete/Home/End/PageUp/PageDown, Win, o'ng Ctrl/Alt.
    private static readonly HashSet<int> ExtendedKeys = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0xA3, 0xA5 };

    private readonly HashSet<int> _keysDown = new();
    private readonly HashSet<int> _buttonsDown = new();
    private readonly object _lock = new();

    public void Move(double x, double y) => SendMouse(MouseMove | MouseAbsolute, x, y, 0);

    public void Button(int button, bool down, double x, double y)
    {
        if (button < 0 || button >= Buttons.Length) return;
        lock (_lock)
        {
            if (down) _buttonsDown.Add(button);
            else _buttonsDown.Remove(button);
        }
        SendMouse(MouseMove | MouseAbsolute | (down ? Buttons[button].Down : Buttons[button].Up), x, y, 0);
    }

    public void Wheel(int delta, double x, double y) => SendMouse(MouseMove | MouseAbsolute | MouseWheel, x, y, delta);

    public void Key(int virtualKey, bool down)
    {
        lock (_lock)
        {
            if (down) _keysDown.Add(virtualKey);
            else _keysDown.Remove(virtualKey);
        }
        SendKey(virtualKey, down);
    }

    public void ReleaseAll()
    {
        int[] keys, buttons;
        lock (_lock)
        {
            keys = _keysDown.ToArray();
            buttons = _buttonsDown.ToArray();
            _keysDown.Clear();
            _buttonsDown.Clear();
        }
        foreach (var key in keys) SendKey(key, false);
        foreach (var button in buttons) Send(new INPUT { type = InputMouse, U = { mi = new MOUSEINPUT { dwFlags = Buttons[button].Up } } });
    }

    private static void SendMouse(uint flags, double x, double y, int wheel)
    {
        // Mutlaq koordinatalar asosiy ekran bo'yicha 0..65535 oralig'ida beriladi.
        Send(new INPUT
        {
            type = InputMouse,
            U = { mi = new MOUSEINPUT { dx = (int)Math.Round(x * 65535), dy = (int)Math.Round(y * 65535), mouseData = unchecked((uint)wheel), dwFlags = flags } },
        });
    }

    private static void SendKey(int virtualKey, bool down)
    {
        var flags = (down ? 0u : KeyUp) | (ExtendedKeys.Contains(virtualKey) ? KeyExtended : 0u);
        Send(new INPUT
        {
            type = InputKeyboard,
            U = { ki = new KEYBDINPUT { wVk = (ushort)virtualKey, wScan = (ushort)MapVirtualKeyW((uint)virtualKey, 0), dwFlags = flags } },
        });
    }

    private static void Send(INPUT input)
    {
        try
        {
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);
}
