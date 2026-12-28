#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.UI;

public enum WindowState {
    Normal,
    Minimized,
    Maximized,
}

[Flags]
public enum WindowFlags {
    None = 0,
    Minimizable = 1,
    Maximizable = 2,
    Closable = 4,
    Standard = Minimizable | Maximizable | Closable,
}

public readonly record struct WindowSnapshot(
    int WindowId,
    string AppId,
    string Title,
    UiRect Bounds,
    UiRect ClientBounds,
    WindowState State,
    bool IsFocused
);

public interface IWindowHost {
    int WindowId { get; }
    void Invalidate();
    void SetTitle(string title);
    void RequestClose();
    void RequestDisplayRefresh();
    void RequestDesktopBackgroundRefresh();
}

public interface IWindowClient {
    void OnOpen(IWindowHost host, UiRect initialClientBounds);
    void OnClose();
    void OnResized(UiRect newClientBounds);
    void Update(UiInputSnapshot input, DateTime localNow, bool isFocused);
    void Render(ICompositor compositor, UiRect clientBounds, bool isFocused);
}

public interface IAppDescriptor {
    string AppId { get; }
    string DisplayName { get; }
    string Category { get; }
    bool AllowMultipleInstances { get; }
    int DefaultWidth { get; }
    int DefaultHeight { get; }
    int MinWidth { get; }
    int MinHeight { get; }
    bool ShowInStartMenu => true;
    bool ShowOnDesktop => false;
    IWindowClient CreateClient();
}

public interface IAppRegistry {
    void Register(IAppDescriptor descriptor);
    IReadOnlyList<IAppDescriptor> GetAll();
    bool TryGet(string appId, out IAppDescriptor? descriptor);
}

public enum WindowSnapSide {
    Left,
    Right,
    Maximize,
    Restore,
}

public interface IWindowManager {
    bool HasOpenWindows { get; }
    int? FocusedWindowId { get; }
    IReadOnlyList<WindowSnapshot> GetWindows();
    void SetWorkArea(UiRect workArea);
    int OpenApp(IAppDescriptor descriptor);
    bool CloseWindow(int windowId);
    bool FocusWindow(int windowId);
    bool ToggleMinimize(int windowId);
    bool ToggleMaximize(int windowId);
    bool SnapWindow(int windowId, WindowSnapSide side) => false;
    bool CycleFocus(bool reverse = false) => false;
    void ToggleShowDesktop() { }
    void ClearFocus();
    void CloseAll();
    bool ConsumeDisplayRefreshRequest();
    bool ConsumeBackgroundRefreshRequest();
    bool Update(UiInputSnapshot input, DateTime localNow);
    void Render(ICompositor compositor);
}
