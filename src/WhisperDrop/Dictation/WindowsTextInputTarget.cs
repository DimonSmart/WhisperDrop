using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace WhisperDrop.Dictation;

public enum TextInsertionStatus
{
    NotRequested,
    Pending,
    Submitted,
    Inserted,
    Skipped,
    Failed
}

/// <summary>
/// A short-lived UI Automation identity. Its COM objects live on one explicitly
/// initialized, windowless MTA thread until insertion or disposal.
/// </summary>
public sealed class WindowsTextInputTarget : ITextInputTarget
{
    private static readonly Guid AutomationClsid = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid AutomationIid = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");

    private readonly IntPtr foregroundWindow;
    private readonly uint processId;
    private readonly TaskCompletionSource<(WindowsTextInputTarget? Target, string? Error)> captured =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> submission = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<(TextInsertionStatus Status, string? Error)> completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int disposed;

    private WindowsTextInputTarget(IntPtr foregroundWindow, uint processId)
    {
        this.foregroundWindow = foregroundWindow;
        this.processId = processId;
    }

    public static Task<(WindowsTextInputTarget? Target, string? Error)> CaptureAsync()
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult<(WindowsTextInputTarget?, string?)>((null, "Windows UI Automation is unavailable."));

        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var pid) == 0)
            return Task.FromResult<(WindowsTextInputTarget?, string?)>((null, "No foreground window was found."));

        var target = new WindowsTextInputTarget(window, pid);
        var worker = new Thread(target.Run) { IsBackground = true, Name = "ParakeetDrop UI Automation" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        return target.captured.Task;
    }

    private void Run()
    {
        IntPtr automation = IntPtr.Zero;
        IntPtr element = IntPtr.Zero;
        var initialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 0)); // COINIT_MULTITHREADED
            initialized = true;
            var clsid = AutomationClsid;
            var iid = AutomationIid;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out automation));

            if (!SameForegroundWindow())
            {
                captured.TrySetResult((null, "The foreground window changed before capture."));
                return;
            }

            var getFocused = Method<GetFocusedElementDelegate>(automation, 8);
            Marshal.ThrowExceptionForHR(getFocused(automation, out element));
            var error = GetEditabilityError(element, processId);
            if (error is not null || !SameForegroundWindow())
            {
                captured.TrySetResult((null, error ?? "The foreground window changed before capture."));
                return;
            }

            captured.TrySetResult((this, null));
            var text = submission.Task.GetAwaiter().GetResult();
            completed.TrySetResult(InsertCore(automation, element, text));
        }
        catch (COMException exception)
        {
            var error = $"UI Automation failed (HRESULT 0x{unchecked((uint)exception.HResult):X8}).";
            if (!captured.TrySetResult((null, error)))
                completed.TrySetResult((TextInsertionStatus.Skipped, error));
        }
        catch (Exception exception)
        {
            var error = $"Windows text input failed ({exception.GetType().Name}, HRESULT 0x{unchecked((uint)exception.HResult):X8}).";
            if (!captured.TrySetResult((null, error)))
                completed.TrySetResult((TextInsertionStatus.Failed, error));
        }
        finally
        {
            if (element != IntPtr.Zero) Marshal.Release(element);
            if (automation != IntPtr.Zero) Marshal.Release(automation);
            if (initialized) CoUninitialize();
        }
    }

    public Task<(TextInsertionStatus Status, string? Error)> InsertAsync(string? text)
    {
        if (Volatile.Read(ref disposed) != 0 || !submission.TrySetResult(text))
            return Task.FromResult<(TextInsertionStatus, string?)>((TextInsertionStatus.Skipped, "The original target is no longer available."));
        return completed.Task;
    }

    private bool SameForegroundWindow() =>
        IsWindow(foregroundWindow) && GetForegroundWindow() == foregroundWindow &&
        GetWindowThreadProcessId(foregroundWindow, out var currentPid) != 0 && currentPid == processId;

    private (TextInsertionStatus Status, string? Error) InsertCore(IntPtr automation, IntPtr element, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (TextInsertionStatus.Skipped, "No text to insert.");

        // Releasing Space alone ends push-to-talk, but Ctrl/Shift may still be down.
        // SendInput does not reset keyboard state. Wait briefly without synthesizing releases.
        var wait = Stopwatch.StartNew();
        while (ModifiersDown())
        {
            if (Volatile.Read(ref disposed) != 0 || !SameForegroundWindow())
                return (TextInsertionStatus.Skipped, "The original foreground window is no longer available.");
            if (wait.Elapsed >= TimeSpan.FromSeconds(2))
                return (TextInsertionStatus.Skipped, "Modifier keys are still held. Release the shortcut and copy the text from history.");
            Thread.Sleep(20);
        }

        if (Volatile.Read(ref disposed) != 0 || !SameForegroundWindow())
            return (TextInsertionStatus.Skipped, "The original foreground window is no longer available.");

        IntPtr current = IntPtr.Zero;
        try
        {
            var focused = Method<GetFocusedElementDelegate>(automation, 8);
            Marshal.ThrowExceptionForHR(focused(automation, out current));
            var error = GetEditabilityError(current, processId);
            if (error is not null)
                return (TextInsertionStatus.Skipped, error);

            var compare = Method<CompareElementsDelegate>(automation, 3);
            Marshal.ThrowExceptionForHR(compare(automation, element, current, out var same));
            if (same == 0)
                return (TextInsertionStatus.Skipped, "The focused text field changed.");

            if (Volatile.Read(ref disposed) != 0 || !SameForegroundWindow() || ModifiersDown())
                return (TextInsertionStatus.Skipped, "The original target or keyboard state changed before submission.");

            // Do not change the clipboard, activate another window, or repeat injection.
            var inputs = BuildInputs(text);
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            var nativeError = Marshal.GetLastWin32Error();
            return sent == inputs.Length
                ? (TextInsertionStatus.Submitted, null)
                : (TextInsertionStatus.Failed, $"SendInput submitted {sent} of {inputs.Length} events (Win32 error {nativeError}; input may be blocked by Windows permissions).");
        }
        finally
        {
            if (current != IntPtr.Zero) Marshal.Release(current);
        }
    }

    private static bool ModifiersDown() =>
        Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);

    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static string? GetEditabilityError(IntPtr element, uint processId)
    {
        if (element == IntPtr.Zero) return "UI Automation did not find a focused control.";
        var type = ReadInt(element, 21);
        if (type is not (50004 or 50030)) return $"The focused control is not an edit or document control (UIA type {type}).";
        if (ReadInt(element, 20) != unchecked((int)processId)) return "The focused control belongs to another process.";
        if (ReadInt(element, 26) == 0 || ReadInt(element, 27) == 0) return "The text field does not have keyboard focus.";
        if (ReadInt(element, 28) == 0) return "The text field is disabled.";
        if (ReadInt(element, 35) != 0) return "Insertion into password fields is not permitted.";
        return null;
    }

    private static int ReadInt(IntPtr element, int methodIndex)
    {
        var getter = Method<GetIntDelegate>(element, methodIndex);
        Marshal.ThrowExceptionForHR(getter(element, out var value));
        return value;
    }

    private static T Method<T>(IntPtr instance, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));

    internal static Input[] BuildInputs(string text)
    {
        // KEYBDINPUT.wScan is a native WORD, not a marshaled C# char.
        // UTF-16 surrogate pairs are sent in order. CR/LF is converted to one Enter.
        var inputs = new List<Input>(text.Length * 2);
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                index++;
            if (ch is '\r' or '\n')
            {
                inputs.Add(Key(0x0D, 0, 0));
                inputs.Add(Key(0x0D, 0, 0x0002));
            }
            else
            {
                inputs.Add(Key(0, ch, 0x0004));
                inputs.Add(Key(0, ch, 0x0004 | 0x0002));
            }
        }

        return inputs.ToArray();
    }

    private static Input Key(ushort key, ushort scan, uint flags) =>
        new() { Type = 1, Keyboard = new KeyboardInput { VirtualKey = key, Scan = scan, Flags = flags } };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            submission.TrySetResult(null);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetFocusedElementDelegate(IntPtr self, out IntPtr element);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CompareElementsDelegate(IntPtr self, IntPtr first, IntPtr second, out int same);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIntDelegate(IntPtr self, out int value);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    // Windows x64 INPUT: 8-byte header followed by a 32-byte union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context,
        ref Guid iid, out IntPtr instance);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
