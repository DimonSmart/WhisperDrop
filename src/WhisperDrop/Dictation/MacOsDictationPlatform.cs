using System.Threading.Tasks;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace WhisperDrop.Dictation;

public sealed class MacOsDictationPlatform : IDictationPlatform
{
    static MacOsDictationPlatform()
    {
        NativeLibrary.SetDllImportResolver(typeof(MacOsDictationPlatform).Assembly, (name, assembly, searchPath) =>
        {
            if (name != "parakeetdrop_dictation") return IntPtr.Zero;
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "native", "libparakeetdrop_dictation.dylib"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "native", "libparakeetdrop_dictation.dylib")),
                Path.Combine(AppContext.BaseDirectory, "Resources", "native", "libparakeetdrop_dictation.dylib")
            };
            foreach (var candidate in candidates)
                if (File.Exists(candidate)) return NativeLibrary.Load(candidate);
            throw new DllNotFoundException("The bundled macOS Push-to-Talk library is missing.");
        });
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void NativeCallback(IntPtr context);

    private static readonly NativeCallback PressCallback = OnPressed;
    private static readonly NativeCallback ReleaseCallback = OnReleased;
    private static readonly NativeCallback OpenCallback = OnOpen;
    private static readonly NativeCallback ToggleCallback = OnToggle;
    private static readonly NativeCallback ExitCallback = OnExit;

    private readonly Action pressed, released, openWindow, toggleEnabled, exit;
    private readonly GCHandle selfHandle;
    private IntPtr nativeHandle;
    private bool disposed;
    private bool enabled = true;
    private bool overlayVisible;
    private string? lastStatus;

    public MacOsDictationPlatform(Action pressed, Action released,
        Action openWindow, Action toggleEnabled, Action exit)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        this.pressed = pressed;
        this.released = released;
        this.openWindow = openWindow;
        this.toggleEnabled = toggleEnabled;
        this.exit = exit;
        selfHandle = GCHandle.Alloc(this);
        try
        {
            nativeHandle = NativeCreate(GCHandle.ToIntPtr(selfHandle), PressCallback, ReleaseCallback,
                OpenCallback, ToggleCallback, ExitCallback);
            if (nativeHandle == IntPtr.Zero)
                throw new InvalidOperationException("Could not create the macOS menu-bar dictation service.");
        }
        catch
        {
            selfHandle.Free();
            throw;
        }
    }

    public string? RegistrationError { get; private set; }

    public bool Configure(string hotkey, bool enable)
    {
        if (disposed) return false;
        if (!DictationHotkeySpec.TryParse(hotkey, out var parsed) || !TryGetMacKeyCode(parsed.Key, out var keyCode))
        {
            RegistrationError = "Invalid shortcut. Use a modifier and a letter, number, Space, or F1–F12.";
            return false;
        }

        var result = NativeConfigure(nativeHandle, keyCode, parsed.Modifiers, enable ? 1 : 0);
        var success = result == 1;
        enabled = enable;
        RegistrationError = result switch
        {
            1 => null,
            -1 => "That shortcut is already in use. Choose another shortcut.",
            -2 => "Allow ParakeetDrop in System Settings → Privacy & Security → Accessibility and Input Monitoring, then enable dictation again.",
            _ => "The macOS background hotkey could not be registered."
        };
        return success;
    }

    public void SetRecordingOverlay(bool visible)
    {
        overlayVisible = visible;
        UpdateNativeState();
    }

    public void SetTrayStatus(string? status)
    {
        lastStatus = status;
        UpdateNativeState();
    }

    public void ShowNotification(string message)
    {
        // The status item's text and tooltip carry actionable failures without activating a window.
        SetTrayStatus(message);
    }

    private void UpdateNativeState()
    {
        if (!disposed) NativeSetState(nativeHandle, lastStatus, overlayVisible ? 1 : 0, enabled ? 1 : 0);
    }

    private static bool TryGetMacKeyCode(uint windowsKey, out ushort keyCode)
    {
        // macOS virtual key codes for the standard US layout; events are matched by key position.
        keyCode = windowsKey switch
        {
            0x20 => 49,
            0x70 => 122, 0x71 => 120, 0x72 => 99, 0x73 => 118,
            0x74 => 96, 0x75 => 97, 0x76 => 98, 0x77 => 100,
            0x78 => 101, 0x79 => 109, 0x7A => 103, 0x7B => 111,
            (uint)'A' => 0, (uint)'S' => 1, (uint)'D' => 2, (uint)'F' => 3, (uint)'H' => 4,
            (uint)'G' => 5, (uint)'Z' => 6, (uint)'X' => 7, (uint)'C' => 8, (uint)'V' => 9,
            (uint)'B' => 11, (uint)'Q' => 12, (uint)'W' => 13, (uint)'E' => 14, (uint)'R' => 15,
            (uint)'Y' => 16, (uint)'T' => 17, (uint)'1' => 18, (uint)'2' => 19, (uint)'3' => 20,
            (uint)'4' => 21, (uint)'6' => 22, (uint)'5' => 23, (uint)'=' => 24, (uint)'9' => 25,
            (uint)'7' => 26, (uint)'-' => 27, (uint)'8' => 28, (uint)'0' => 29, (uint)']' => 30,
            (uint)'O' => 31, (uint)'U' => 32, (uint)'[' => 33, (uint)'I' => 34, (uint)'P' => 35,
            (uint)'L' => 37, (uint)'J' => 38, (uint) '\'' => 39, (uint)'K' => 40,
            (uint)';' => 41, (uint)'\\' => 42, (uint)',' => 43, (uint)'/' => 44, (uint)'N' => 45,
            (uint)'M' => 46, (uint)'.' => 47, _ => ushort.MaxValue
        };
        return keyCode != ushort.MaxValue;
    }

    private static MacOsDictationPlatform? Get(IntPtr context)
    {
        try { return GCHandle.FromIntPtr(context).Target as MacOsDictationPlatform; }
        catch (InvalidOperationException) { return null; }
    }

    // Native callbacks arrive on the AppKit main run loop; invoke immediately so the target
    // identity is captured before a user can move focus to another application.
    private static void OnPressed(IntPtr context) => Get(context)?.pressed();
    private static void OnReleased(IntPtr context) => Get(context)?.released();
    private static void OnOpen(IntPtr context) => Get(context)?.openWindow();
    private static void OnToggle(IntPtr context) => Get(context)?.toggleEnabled();
    private static void OnExit(IntPtr context) => Get(context)?.exit();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (nativeHandle != IntPtr.Zero)
        {
            NativeDispose(nativeHandle);
            nativeHandle = IntPtr.Zero;
        }
        selfHandle.Free();
    }

    private const string Library = "parakeetdrop_dictation";

    [DllImport(Library, EntryPoint = "pd_dictation_create", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NativeCreate(IntPtr context, NativeCallback pressed, NativeCallback released,
        NativeCallback open, NativeCallback toggle, NativeCallback exit);
    [DllImport(Library, EntryPoint = "pd_dictation_configure", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeConfigure(IntPtr handle, ushort keyCode, uint modifiers, int enabled);
    [DllImport(Library, EntryPoint = "pd_dictation_set_state", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern void NativeSetState(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string? status, int recording, int enabled);
    [DllImport(Library, EntryPoint = "pd_dictation_dispose", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NativeDispose(IntPtr handle);
}

public sealed class MacOsTextInputTarget : ITextInputTarget
{
    private IntPtr handle;
    private MacOsTextInputTarget(IntPtr handle) => this.handle = handle;
    public static MacOsTextInputTarget? Capture()
    {
        var target = NativeCapture();
        return target == IntPtr.Zero ? null : new MacOsTextInputTarget(target);
    }

    public Task<(TextInsertionStatus Status, string? Error)> InsertAsync(string? text)
        => Task.FromResult<(TextInsertionStatus, string?)>((Insert(text), null));

    private TextInsertionStatus Insert(string? text)
    {
        if (handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(MacOsTextInputTarget));
        if (string.IsNullOrWhiteSpace(text)) return TextInsertionStatus.Skipped;
        var result = NativeInsert(handle, text, (nuint)text.Length);
        return result switch { 1 => TextInsertionStatus.Submitted, 0 => TextInsertionStatus.Skipped, _ => TextInsertionStatus.Failed };
    }

    public void Dispose()
    {
        if (handle == IntPtr.Zero) return;
        NativeTargetDispose(handle);
        handle = IntPtr.Zero;
    }

    [DllImport("parakeetdrop_dictation", EntryPoint = "pd_target_capture", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NativeCapture();
    [DllImport("parakeetdrop_dictation", EntryPoint = "pd_target_insert", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int NativeInsert(IntPtr target, [MarshalAs(UnmanagedType.LPWStr)] string text, nuint length);
    [DllImport("parakeetdrop_dictation", EntryPoint = "pd_target_dispose", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NativeTargetDispose(IntPtr target);
}
