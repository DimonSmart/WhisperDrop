using System;
using System.Threading.Tasks;

namespace WhisperDrop.Dictation;

public interface ITextInputTarget : IDisposable
{
    Task<(TextInsertionStatus Status, string? Error)> InsertAsync(string? text);
}

public interface IDictationPlatform : IDisposable
{
    string? RegistrationError { get; }
    bool Configure(string hotkey, bool enable);
    void SetRecordingOverlay(bool visible);
    void SetTrayStatus(string? status);
    void ShowNotification(string message);
}

public readonly record struct DictationHotkeySpec(uint Modifiers, uint Key)
{
    public const uint Alt = 1, Ctrl = 2, Shift = 4;
    public static DictationHotkeySpec Default => new(Ctrl | Shift, 0x20);

    public static bool TryParse(string? input, out DictationHotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var parts = input.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        uint modifiers = 0, key = 0;
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": case "CONTROL": modifiers |= Ctrl; break;
                case "SHIFT": modifiers |= Shift; break;
                case "ALT": modifiers |= Alt; break;
                case "SPACE": if (key != 0) return false; key = 0x20; break;
                default:
                    var token = part.ToUpperInvariant();
                    if (key != 0) return false;
                    if (token.Length == 1 && token[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')
                        key = token[0];
                    else if (token.Length > 1 && token[0] == 'F' &&
                        int.TryParse(token[1..], out var f) && f is >= 1 and <= 12)
                        key = (uint)(0x70 + f - 1);
                    else return false;
                    break;
            }
        }
        if (modifiers == 0 || key == 0) return false;
        spec = new(modifiers, key);
        return true;
    }
}
