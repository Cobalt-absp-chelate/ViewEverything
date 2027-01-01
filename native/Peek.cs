using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Accessibility;

namespace ViewEverything;

public sealed class Peek : IDisposable
{
    private const int KeyboardLowLevel = 13;
    private const int KeyDown = 0x0100;
    private const int KeyUp = 0x0101;
    private const int SystemKeyDown = 0x0104;
    private const int SystemKeyUp = 0x0105;
    private const uint SelectionItems = 1;
    private const uint ItemsInViewOrder = 0x80000000;
    private const uint FileSystemPath = 0x80058000;
    private const uint NonBrowsingGuiStates = 0x1f;
    private const uint RootAncestor = 2;
    private const int ClientObject = -4;
    private const int SelectedState = 0x2;

    private static readonly Guid ShellWindowsClass = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid TopLevelBrowserService = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid ShellFolderId = new("000214E6-0000-0000-C000-000000000046");

    private readonly Action<string[], Rectangle> open;
    private readonly Action close;
    private readonly Func<bool> visible;
    private readonly Func<nint, bool>? isPreviewTarget;
    private readonly Control dispatcher = new() { Visible = false };
    private readonly KeyboardProc keyboardProc;
    private nint hook;
    private Keys key;
    private Modifiers modifiers;
    private bool keyHeld;
    private bool keyConsumed;
    private bool resolving;
    private sealed record Request(nint Window, nint Focus);
    private Request? requested;
    private bool disposed;
    private int configuration;

    public Peek(Action<string[], Rectangle> open, Action close, Func<bool> visible, Func<nint, bool>? isPreviewTarget = null)
    {
        this.open = open;
        this.close = close;
        this.visible = visible;
        this.isPreviewTarget = isPreviewTarget;
        keyboardProc = HandleKeyboard;
        _ = dispatcher.Handle;
    }

    public void Configure(string shortcut)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var (newKey, newModifiers) = ParseShortcut(shortcut);
        if (newKey == key && newModifiers == modifiers)
            return;

        if (newKey == Keys.None)
            RemoveHook();
        else if (hook == 0)
        {
            hook = SetWindowsHookEx(KeyboardLowLevel, keyboardProc, GetModuleHandle(null), 0);
            if (hook == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        configuration++;
        requested = null;
        key = newKey;
        modifiers = newModifiers;
        keyHeld = IsDown(key);
        keyConsumed = false;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        RemoveHook();
        dispatcher.Dispose();
    }

    private void RemoveHook()
    {
        if (hook == 0)
            return;

        UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private nint HandleKeyboard(int code, nint message, nint data)
    {
        if (code != 0 || (Keys)Marshal.ReadInt32(data) != key)
            return CallNextHookEx(hook, code, message, data);

        if (message == KeyUp || message == SystemKeyUp)
        {
            keyHeld = false;
            if (keyConsumed)
            {
                keyConsumed = false;
                return 1;
            }

            return CallNextHookEx(hook, code, message, data);
        }

        if (message != KeyDown && message != SystemKeyDown)
            return CallNextHookEx(hook, code, message, data);

        if (keyHeld)
            return keyConsumed ? 1 : CallNextHookEx(hook, code, message, data);

        keyHeld = true;
        if (GetModifiers() != modifiers)
            return CallNextHookEx(hook, code, message, data);

        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return CallNextHookEx(hook, code, message, data);

        nint focus = GetShellFocus(foreground);
        if (focus == 0 && !IsPreviewForeground(foreground))
            return CallNextHookEx(hook, code, message, data);

        int version = configuration;
        keyConsumed = TryPost(() => Dispatch(foreground, focus, version));
        return keyConsumed ? 1 : CallNextHookEx(hook, code, message, data);
    }

    private void Dispatch(nint foreground, nint focus, int version)
    {
        if (disposed || version != configuration || GetForegroundWindow() != foreground)
            return;

        if (focus == 0 ? !IsPreviewForeground(foreground) : GetShellFocus(foreground) != focus)
            return;

        if (visible() || focus == 0)
        {
            requested = null;
            close();
            return;
        }

        // A second tap cancels even while Explorer is still answering the first.
        requested = requested is {} pending && pending.Window == foreground && pending.Focus == focus
            ? null : new Request(foreground, focus);
        StartResolution();
    }

    private void StartResolution()
    {
        if (resolving || requested is not {} job || disposed) return;

        // Explorer and its extensions can block during COM calls. Keep those calls
        // off the thread that receives Windows' low-level keyboard notifications.
        resolving = true;
        var worker = new Thread(() => Resolve(job))
        {
            IsBackground = true,
            Name = "Explorer preview selection"
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private bool IsPreviewForeground(nint window)
    {
        if (isPreviewTarget is null || !TryGetGuiInfo(window, out var gui, out uint processId) ||
            processId != Environment.ProcessId || gui.Caret != 0 || (gui.Flags & NonBrowsingGuiStates) != 0)
        {
            return false;
        }

        return isPreviewTarget(window);
    }

    private void Resolve(Request job)
    {
        Selection? selection = null;
        try
        {
            selection = FindSelection(job.Window, job.Focus);
        }
        catch (Exception error) when (error is ExternalException or InvalidCastException or InvalidComObjectException
            or ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Debug.WriteLine(error);
        }
        finally
        {
            TryPost(() =>
            {
                resolving = false;
                if (disposed) return;
                if (!ReferenceEquals(requested, job)) { StartResolution(); return; }
                requested = null;
                if (GetForegroundWindow() == job.Window && GetShellFocus(job.Window) == job.Focus &&
                    !visible() && selection is { } item)
                {
                    open(item.Paths, item.Source);
                }
            });
        }
    }

    private bool TryPost(Action callback)
    {
        try
        {
            dispatcher.BeginInvoke(callback);
            return true;
        }
        catch (InvalidOperationException)
        {
            // The message window was destroyed during shutdown.
            return false;
        }
    }

    private static nint GetShellFocus(nint foreground)
    {
        string windowClass = GetClass(foreground);
        if (windowClass is not ("CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW"))
            return 0;

        if (!TryGetGuiInfo(foreground, out var gui, out _) || gui.Focus == 0 ||
            gui.Caret != 0 || (gui.Flags & NonBrowsingGuiStates) != 0 ||
            GetAncestor(gui.Focus, RootAncestor) != foreground)
        {
            return 0;
        }

        // Requiring the folder view excludes edits, the navigation tree, and the
        // address and search controls even when they do not use a native caret.
        string focusClass = GetClass(gui.Focus);
        if (focusClass is not ("DirectUIHWND" or "SysListView32" or "SHELLDLL_DefView"))
            return 0;

        for (nint child = gui.Focus; child != 0 && child != foreground; child = GetParent(child))
        {
            if (GetClass(child) == "SHELLDLL_DefView")
                return gui.Focus;
        }

        return 0;
    }

    private static bool TryGetGuiInfo(nint window, out GuiThreadInfo info, out uint processId)
    {
        uint thread = GetWindowThreadProcessId(window, out processId);
        info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info);
    }

    private static Selection? FindSelection(nint foreground, nint focus)
    {
        var type = Type.GetTypeFromCLSID(ShellWindowsClass, throwOnError: true)!;
        var windows = (IShellWindows)Activator.CreateInstance(type)!;
        try
        {
            if (GetClass(foreground) is "Progman" or "WorkerW")
            {
                object desktop = 0;
                object? unused = null;
                object? window = windows.FindWindowSW(ref desktop, ref unused, 8, out _, 1);
                return ReadSelection(window, focus);
            }

            int count = windows.Count;
            for (int index = 0; index < count; index++)
            {
                object? window = windows.Item(index);
                if (window is IExplorerFrame frame && frame.Hwnd == foreground.ToInt64())
                {
                    // ReadSelection also checks that the view contains the focus.
                    // Explorer can register more than one tab under the same frame.
                    var result = ReadSelection(window, focus);
                    if (result is not null)
                        return result;
                }
                else
                {
                    Release(window);
                }
            }

            return null;
        }
        finally
        {
            Release(windows);
        }
    }

    private static Selection? ReadSelection(object? window, nint focus)
    {
        IShellBrowser? browser = null;
        IShellView? view = null;
        try
        {
            if (window is not IShellServiceProvider provider ||
                provider.QueryService(in TopLevelBrowserService, typeof(IShellBrowser).GUID, out browser) != 0 ||
                browser is null || browser.QueryActiveShellView(out view) != 0 ||
                view is not IFolderView folderView || view.GetWindow(out nint viewWindow) != 0 ||
                viewWindow == 0 || (viewWindow != focus && !IsChild(viewWindow, focus)))
            {
                return null;
            }

            return ReadFolderSelection(folderView, viewWindow, focus);
        }
        catch (COMException error)
        {
            // A window or tab can close while the Shell list is being enumerated.
            Debug.WriteLine(error);
            return null;
        }
        finally
        {
            Release(view);
            Release(browser);
            Release(window);
        }
    }

    private static Selection? ReadFolderSelection(IFolderView view, nint viewWindow, nint focus)
    {
        IEnumIdList? items = null;
        object? folder = null;
        nint parent = 0;
        nint focused = 0;
        try
        {
            if (view.ItemCount(SelectionItems, out int count) != 0 || count == 0 ||
                view.Items(SelectionItems | ItemsInViewOrder, typeof(IEnumIdList).GUID, out items) != 0 || items is null ||
                view.GetFolder(in ShellFolderId, out folder) != 0 || folder is null ||
                SHGetIDListFromObject(folder, out parent) != 0 || parent == 0)
            {
                return null;
            }

            if (view.GetFocusedItem(out int focusIndex) == 0 && focusIndex >= 0)
                view.Item(focusIndex, out focused);

            var selected = new List<string>();
            int primaryIndex = -1;
            Rectangle bounds = default;
            while (items.Next(1, out nint child, out _) == 0)
            {
                nint full = ILCombine(parent, child);
                try
                {
                    if (full != 0 && ReadName(full, FileSystemPath) is { } path && File.Exists(path))
                    {
                        bool primary = focused != 0 && ILIsEqual(focused, child);
                        if (selected.Count == 0 || primary)
                        {
                            bounds = primary ? SelectedBounds(focus, ReadName(full, 0)) : Rectangle.Empty;
                            if (bounds.IsEmpty) bounds = EstimateBounds(view, viewWindow, child);
                        }
                        if (primary)
                            primaryIndex = selected.Count;
                        selected.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(full);
                    Marshal.FreeCoTaskMem(child);
                }
            }

            if (selected.Count == 0)
                return null;
            if (primaryIndex > 0)
            {
                string primary = selected[primaryIndex];
                selected.RemoveAt(primaryIndex);
                selected.Insert(0, primary);
            }
            return new Selection(selected.ToArray(), bounds);
        }
        finally
        {
            Marshal.FreeCoTaskMem(parent);
            Marshal.FreeCoTaskMem(focused);
            Release(folder);
            Release(items);
        }
    }

    private static string? ReadName(nint pidl, uint kind)
    {
        int status = SHGetNameFromIDList(pidl, kind, out nint text);
        try
        {
            return status == 0 ? Marshal.PtrToStringUni(text) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static Rectangle SelectedBounds(nint focus, string? name)
    {
        if (string.IsNullOrEmpty(name))
            return Rectangle.Empty;

        IAccessible? container = null;
        object? selected = null;
        try
        {
            if (AccessibleObjectFromWindow(focus, ClientObject, typeof(IAccessible).GUID, out container) != 0 ||
                container is null)
            {
                return Rectangle.Empty;
            }

            selected = container.accFocus;
            IAccessible item = selected as IAccessible ?? container;
            object child = selected is int id ? id : 0;
            if (!string.Equals(item.get_accName(child), name, StringComparison.CurrentCultureIgnoreCase) ||
                item.get_accState(child) is not int state || (state & SelectedState) == 0)
            {
                return Rectangle.Empty;
            }

            item.accLocation(out int x, out int y, out int width, out int height, child);
            return width > 0 && height > 0 ? new Rectangle(x, y, width, height) : Rectangle.Empty;
        }
        catch (COMException)
        {
            return Rectangle.Empty;
        }
        finally
        {
            Release(selected);
            Release(container);
        }
    }

    private static Rectangle EstimateBounds(IFolderView view, nint viewWindow, nint child)
    {
        if (view.GetItemPosition(child, out Point point) != 0 ||
            !ClientToScreen(viewWindow, ref point) || !GetWindowRect(viewWindow, out NativeRect region))
        {
            return Rectangle.Empty;
        }

        var viewBounds = Rectangle.FromLTRB(region.Left, region.Top, region.Right, region.Bottom);
        if (!viewBounds.Contains(point))
            return Rectangle.Empty;

        int size = 48;
        if (view.GetSpacing(out Point spacing) == 0)
            size = Math.Clamp(Math.Min(spacing.X, spacing.Y), 16, 96);

        return Rectangle.Intersect(viewBounds, new Rectangle(point, new Size(size, size)));
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.ReleaseComObject(value);
    }

    private static string GetClass(nint window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static (Keys Key, Modifiers Modifiers) ParseShortcut(string shortcut)
    {
        Keys parsedKey = Keys.None;
        Modifiers parsedModifiers = Modifiers.None;
        foreach (string part in shortcut.Split('+', StringSplitOptions.TrimEntries))
        {
            Modifiers modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => Modifiers.Control,
                "SHIFT" => Modifiers.Shift,
                "ALT" => Modifiers.Alt,
                "WIN" or "WINDOWS" => Modifiers.Windows,
                _ => Modifiers.None
            };

            if (modifier != Modifiers.None)
            {
                parsedModifiers |= modifier;
                continue;
            }

            if (parsedKey != Keys.None)
                return default;

            if (part.Equals("Spacebar", StringComparison.OrdinalIgnoreCase))
                parsedKey = Keys.Space;
            else if (part.Length == 1 && char.IsAsciiDigit(part[0]))
                parsedKey = Keys.D0 + (part[0] - '0');
            else if (!Enum.TryParse(part, true, out parsedKey))
                return default;
        }

        if (parsedKey < Keys.Back || (int)parsedKey > 255 || !Enum.IsDefined(parsedKey) ||
            parsedKey is Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin or
                Keys.LShiftKey or Keys.RShiftKey or Keys.LControlKey or Keys.RControlKey or Keys.LMenu or Keys.RMenu)
        {
            return default;
        }

        return (parsedKey, parsedModifiers);
    }

    private static bool IsDown(Keys value) => GetAsyncKeyState((int)value) < 0;

    private static Modifiers GetModifiers()
    {
        Modifiers current = Modifiers.None;
        if (IsDown(Keys.ControlKey))
            current |= Modifiers.Control;
        if (IsDown(Keys.ShiftKey))
            current |= Modifiers.Shift;
        if (IsDown(Keys.Menu))
            current |= Modifiers.Alt;
        if (IsDown(Keys.LWin) || IsDown(Keys.RWin))
            current |= Modifiers.Windows;
        return current;
    }

    [Flags]
    private enum Modifiers { None = 0, Control = 1, Shift = 2, Alt = 4, Windows = 8 }

    private readonly record struct Selection(string[] Paths, Rectangle Source);

    private delegate nint KeyboardProc(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public NativeRect CaretRect;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, KeyboardProc callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint handle);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint handle, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo information);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern nint GetParent(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsChild(nint parent, nint child);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint window, int objectId, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [DllImport("shell32.dll")]
    private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object value, out nint pidl);

    [DllImport("shell32.dll")]
    private static extern nint ILCombine(nint parent, nint child);

    [DllImport("shell32.dll")]
    private static extern bool ILIsEqual(nint first, nint second);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(nint pidl, uint kind, out nint name);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellWindows
    {
        [DispId(1610743808)]
        int Count { get; }

        [DispId(0)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item([MarshalAs(UnmanagedType.Struct)] object index);

        [DispId(1610743816)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object location,
            [MarshalAs(UnmanagedType.Struct)] ref object? root, int windowClass, out int window, int options);
    }

    [ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IExplorerFrame
    {
        [DispId(-515)]
        long Hwnd { get; }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid service, in Guid iid, out IShellBrowser? browser);
    }

    // IUnknown interfaces are positional, including unused members before
    // the ones this class calls. Preserve their Windows SDK vtable order.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out IShellView? view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        [PreserveSig] int GetWindow(out nint window);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void GetCurrentViewMode();
        void SetCurrentViewMode();
        [PreserveSig] int GetFolder(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? folder);
        [PreserveSig] int Item(int index, out nint child);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, in Guid iid, out IEnumIdList? items);
        void GetSelectionMarkedItem();
        [PreserveSig] int GetFocusedItem(out int index);
        [PreserveSig] int GetItemPosition(nint child, out Point position);
        [PreserveSig] int GetSpacing(out Point spacing);
    }

    [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumIdList
    {
        [PreserveSig] int Next(uint count, out nint child, out uint fetched);
    }
}
