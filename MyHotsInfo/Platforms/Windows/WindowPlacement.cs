using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace MyHotsInfo.WinUI;

/// <summary>Where the main window opens: maximized on the monitor just left of the primary one
/// when there is one, otherwise on its own monitor (restoring it leaves it 20% taller than the
/// WinUI default, centered there); and raising it when a game starts or ends.</summary>
public static class WindowPlacement {
    public static void Place(Microsoft.UI.Xaml.Window window) {
        var appWindow = window.AppWindow;
        var display = LeftOfPrimary() ?? DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;

        var width = Math.Min(appWindow.Size.Width, work.Width);
        var height = Math.Min((int)(appWindow.Size.Height * 1.2), work.Height);
        appWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));

        // The prematch cards don't fit the restored size.
        (appWindow.Presenter as OverlappedPresenter)?.Maximize();
    }

    private const string GameProcess = "HeroesOfTheStorm_x64";

    /// <summary>
    /// Raises the window above the others, restoring it if minimized, without taking the focus:
    /// the game keeps the keyboard and mouse, and a fullscreen game isn't minimized by losing it.
    /// Not when the window shares the game's monitor, where it would cover the game (the phone
    /// view is for that case).
    /// </summary>
    public static void BringToFront(Microsoft.UI.Xaml.Window window) {
        if (window.AppWindow.Presenter is not OverlappedPresenter presenter || OnGameMonitor(window.AppWindow)) {
            return;
        }

        if (presenter.State == OverlappedPresenterState.Minimized) {
            presenter.Restore(false);
        }

        // A window that isn't the foreground one can't just be moved to the top, but it can be
        // made topmost; dropping that again leaves it on top of the others.
        if (!presenter.IsAlwaysOnTop) {
            presenter.IsAlwaysOnTop = true;
            presenter.IsAlwaysOnTop = false;
        }
    }

    /// <summary>
    /// Whether the window is on the game's monitor: the one its window is on, or the primary
    /// one, where it opens, when it isn't running.
    /// </summary>
    private static bool OnGameMonitor(AppWindow appWindow) {
        var mine = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest);
        var game = GameWindow() is { } hwnd
            ? DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd), DisplayAreaFallback.Primary)
            : DisplayArea.Primary;
        return mine.DisplayId.Value == game.DisplayId.Value;
    }

    private static IntPtr? GameWindow() {
        var processes = Process.GetProcessesByName(GameProcess);
        try {
            var hwnd = processes.Select(p => p.MainWindowHandle).FirstOrDefault(h => h != IntPtr.Zero);
            return hwnd == IntPtr.Zero ? null : hwnd;
        }
        finally {
            foreach (var p in processes) {
                p.Dispose();
            }
        }
    }

    private static DisplayArea? LeftOfPrimary() {
        var primary = DisplayArea.Primary.OuterBounds;
        DisplayArea? best = null;

        // Indexed rather than enumerated: enumerating FindAll()'s result has thrown in some
        // Windows App SDK versions.
        var all = DisplayArea.FindAll();
        for (var i = 0; i < all.Count; i++) {
            var bounds = all[i].OuterBounds;
            if (bounds.X + bounds.Width <= primary.X && (best is null || bounds.X > best.OuterBounds.X)) {
                best = all[i];
            }
        }

        return best;
    }
}
