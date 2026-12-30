using System.Runtime.InteropServices;

namespace Reel;

// Keeps the PC from going to sleep part way through a long job. The screen can still turn off.
public partial class MainWindow
{
    const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    // Call on the UI thread whenever a scan or the thumbnail queue starts or ends. The request
    // belongs to that thread, and Windows drops it by itself if the app closes.
    void KeepAwake() =>
        SetThreadExecutionState(_scan != null || _bulk != null ? Continuous | SystemRequired : Continuous);
}
