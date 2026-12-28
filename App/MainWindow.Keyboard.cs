using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Shengun.Core;

namespace Shengun.App;

public partial class MainWindow
{
    private static readonly Dictionary<Key, string> HeldKeys = new()
    {
        [Key.Enter] = "Enter",
        [Key.Back] = "Backspace",
        [Key.Tab] = "Tab",
        [Key.Escape] = "GoBack",
        [Key.Left] = "ArrowLeft",
        [Key.Right] = "ArrowRight",
        [Key.Up] = "ArrowUp",
        [Key.Down] = "ArrowDown",
        [Key.PageUp] = "PageUp",
        [Key.PageDown] = "PageDown",
    };

    private static readonly Dictionary<Key, int> TappedKeys = new()
    {
        [Key.Delete] = 112,
        [Key.Home] = 122,
        [Key.End] = 123,
    };

    private readonly HashSet<Key> _held = [];
    private Task _typing = Task.CompletedTask;
    private volatile bool _active;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!PhoneKeys.IsEnabled) return;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = !e.IsRepeat && RunShortcut(e.Key);
        }
        else if (HeldKeys.TryGetValue(e.Key, out var held))
        {
            e.Handled = true;
            if (_held.Add(e.Key)) Type(emulator => emulator.Key(held, true));
        }
        else if (TappedKeys.TryGetValue(e.Key, out var tapped))
        {
            e.Handled = true;
            if (!e.IsRepeat) Type(emulator => emulator.Tap(tapped));
        }
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        Release(e.Key);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (!PhoneKeys.IsEnabled) return;
        var text = string.Concat(e.Text.Where(letter => !char.IsControl(letter)));
        if (text.Length > 0) Type(emulator => emulator.TypeAsync(text));
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _active = true;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        _active = false;
        foreach (var key in _held.ToArray()) Release(key);
    }

    private void Release(Key key)
    {
        if (_held.Remove(key)) Type(emulator => emulator.Key(HeldKeys[key], false));
    }

    private bool RunShortcut(Key key)
    {
        switch (key)
        {
            case Key.V:
                Type(emulator => Clipboard.ContainsText() ? emulator.PasteAsync(Clipboard.GetText()) : Task.CompletedTask);
                return true;
            case Key.C or Key.X:
                Type(emulator => CopyAsync(emulator, key));
                return true;
            case Key.A or Key.Z:
                Type(emulator => emulator.Shortcut(Letter(key)));
                return true;
            default:
                return false;
        }
    }

    private static async Task CopyAsync(Emulator emulator, Key key)
    {
        emulator.Shortcut(Letter(key));
        await Task.Delay(400);
        var text = await emulator.ReadClipboardAsync();
        if (text.Length > 0) Clipboard.SetText(text);
    }

    private static string Letter(Key key) => key.ToString().ToLowerInvariant();

    private void Type(Action<Emulator> work) =>
        Type(emulator =>
        {
            work(emulator);
            return Task.CompletedTask;
        });

    private void Type(Func<Emulator, Task> work)
    {
        if (_emulator is { } emulator) _typing = TypeAfterAsync(_typing, () => work(emulator));
    }

    private static async Task TypeAfterAsync(Task previous, Func<Task> work)
    {
        await previous;
        try
        {
            await work();
        }
        catch (Exception e)
        {
            Trace.WriteLine(e);
        }
    }

    private Task DriveGamepadAsync(Emulator emulator, CancellationToken cancellation) =>
        KeepRunningAsync(() => emulator.DriveGamepadAsync(ReadGamepad, cancellation), cancellation);

    private GamepadState? ReadGamepad() =>
        GamepadState.Read() is { } state ? _active ? state : default(GamepadState) : null;
}
