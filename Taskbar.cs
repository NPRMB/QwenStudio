using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;

internal sealed partial class Desk
{
    bool taskError;

    void SetupTaskbar()
    {
        win.TaskbarItemInfo = new TaskbarItemInfo();
        win.Activated += delegate { taskError = false; UpdateTaskbar(); };
    }

    void UpdateTaskbar()
    {
        var item = win.TaskbarItemInfo;
        if (item == null) return;
        bool active = sending || job != null;
        double total = Math.Max(0, Math.Min(1, (ordinal + fraction) / Math.Max(1, tune.Copies)));
        var state = TaskbarItemProgressState.None;
        double value = 0;
        if (active && !online)
        {
            state = TaskbarItemProgressState.Paused;
            value = Math.Max(.05, total);
        }
        else if (active)
        {
            // Loading and decoding have no measurable progress. A batch keeps its overall position.
            bool measured = fraction > 0 && fraction < 1 || tune.Copies > 1 && total > 0;
            state = measured ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
            value = measured ? total : 0;
        }
        else if (failed || taskError)
        {
            state = TaskbarItemProgressState.Error;
            value = 1;
        }
        if (item.ProgressState != state) item.ProgressState = state;
        if (Math.Abs(item.ProgressValue - value) > .001) item.ProgressValue = value;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags, Count, Timeout; }
    [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);

    // Flash the taskbar button until the window comes to the front. No sound, no popup.
    void FlashTaskbar()
    {
        if (win.IsActive) return;
        IntPtr handle = new WindowInteropHelper(win).Handle;
        if (handle == IntPtr.Zero) return;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf(typeof(FlashInfo)), Window = handle, Flags = 2 | 12, Count = UInt32.MaxValue };
        FlashWindowEx(ref info);
    }
}
