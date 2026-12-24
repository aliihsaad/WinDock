using System.Runtime.InteropServices;

namespace WinDock;

/// <summary>
/// Brings a window to the front on behalf of the phone.
///
/// Windows lets a background program do this only if it produced the latest
/// input. A tap on the phone is not input on the PC, so without help Windows
/// refuses and the app stays where it was. One empty mouse event makes this
/// helper the source of the latest input. It moves nothing, presses nothing and
/// changes no Windows setting. PowerToys FancyZones switches windows the same way.
/// </summary>
internal static class Foreground
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

    internal static bool Bring(IntPtr window) => Bring(window, Touchpad.Send, SetForegroundWindow);

    // The Windows calls are parameters so tests can check the order without real input.
    internal static bool Bring(IntPtr window, Func<Touchpad.Input[], uint> send, Func<IntPtr, bool> activate)
    {
        // The result is ignored on purpose: if Windows blocks the event, the
        // activation below fails and reports it.
        send([new Touchpad.Input()]);
        return activate(window);
    }
}
