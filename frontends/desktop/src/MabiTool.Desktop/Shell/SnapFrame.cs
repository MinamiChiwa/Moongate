using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;

namespace MabiTool.Desktop.Shell;

/// <summary>
/// 让无边框主窗口保留 Windows 系统贴靠、稳定缩放与边框命中测试。
/// <para>
/// <c>WindowDecorations="None"</c> 时 Avalonia 不给窗口 <c>WS_THICKFRAME</c>，而拖到边缘半屏、拖到顶部最大化和
/// <c>Win+←/→</c> 都要求窗口带这个样式。这里通过样式回调补回 <c>WS_THICKFRAME</c>；Avalonia 对无装饰窗口的
/// <c>WM_NCCALCSIZE</c> 返回整窗为客户区，所以普通状态下不出现系统边框。最大化时系统把带 <c>WS_THICKFRAME</c>
/// 的窗口按边框厚度放大到工作区之外，钩子把客户区按同样厚度收回，内容恰好铺满工作区，不盖住任务栏也不被裁。
/// </para>
/// <para>
/// 原生缩放修复：在 <c>WM_NCHITTEST</c> 里按真实窗口矩形和 DPI 直接返回四边四角的命中结果（避免落到 XAML 感应条再转回
/// 无坐标的 <c>BeginResizeDrag</c>）；在 <c>WM_ENTERSIZEMOVE</c>／<c>WM_SIZING</c>／<c>WM_MOVING</c>／
/// <c>WM_EXITSIZEMOVE</c> 与 <c>WM_WINDOWPOSCHANGING</c> 中拦截 Avalonia 布局回流对 <c>SetWindowPlacement</c> 的误改
/// （包括 <c>WS_THICKFRAME</c> 无边框窗口被按系统边框厚度外扩导致的尺寸跳动、拖动左/左上/左下角时位置漂移或纵向抖动）。
/// 拖动或缩放中跨到缩放比例不同的显示器时，<c>WM_DPICHANGED</c> 的建议矩形成为新的期望矩形，
/// Avalonia 按它调整窗口的那次变更放行，否则窗口会停在两块显示器的分界处。
/// </para>
/// <para>
/// 最大化按钮标记为 <see cref="WindowDecorationsElementRole.MaximizeButton"/>，并开启
/// <see cref="Window.ExtendClientAreaToDecorationsHint"/>：Avalonia 据此对该按钮区域的 <c>WM_NCHITTEST</c> 返回
/// <c>HTMAXBUTTON</c>（Windows 11 悬停时显示贴靠布局），并把这块区域的非客户区鼠标消息转回按钮，悬停、按下、点击照常。
/// </para>
/// 只在真实的 Win32 窗口上生效；无界面测试和其他平台不做任何改动。
/// </summary>
public static class SnapFrame
{
    private const uint ThickFrame = 0x00040000;
    private const uint Caption = 0x00C00000;
    private const uint WmWindowPosChanging = 0x0046;
    private const uint WmNcCalcSize = 0x0083;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmNcLButtonDown = 0x00A1;
    private const uint WmSizing = 0x0214;
    private const uint WmMoving = 0x0216;
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;
    private const uint WmDpiChanged = 0x02E0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int BorderColorAttribute = 34;
    private const uint NoBorderColor = 0xFFFFFFFE;

    public const int HtLeft = 10;
    public const int HtRight = 11;
    public const int HtTop = 12;
    public const int HtTopLeft = 13;
    public const int HtTopRight = 14;
    public const int HtBottom = 15;
    public const int HtBottomLeft = 16;
    public const int HtBottomRight = 17;

    private enum SizeMoveMode { None, Sizing, Moving }

    private sealed class HookState
    {
        public bool InSizeMove;
        public SizeMoveMode Mode;
        public PixelRect ExpectedRect;
        public bool DpiResize;
    }

    public static void Attach(Window window, Control? maximizeButton = null)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == IntPtr.Zero)
            return;
        Win32Properties.AddWindowStylesCallback(window, (style, exStyle) => (style | ThickFrame, exStyle));
        var state = new HookState();
        Win32WndProc.Add(window, (nint h, uint message, nint wParam, nint lParam, ref bool handled) =>
            Hook(state, h, message, wParam, lParam, ref handled));
        // 圆角和外圈由界面自己画：系统圆角与 Windows 11 的 1 像素描边都关掉，透明边角保持原样。
        Win32Properties.SetWindowCornerPreference(window, Win32Properties.WindowCornerPreference.DoNotRound);
        var none = NoBorderColor;
        _ = DwmSetWindowAttribute(hwnd, BorderColorAttribute, ref none, sizeof(uint));
        if (maximizeButton is not null)
        {
            WindowDecorationProperties.SetElementRole(maximizeButton, WindowDecorationsElementRole.MaximizeButton);
            window.ExtendClientAreaToDecorationsHint = true;
        }
    }

    /// <summary>
    /// 从窗口边缘／角落感测区开始调整窗口尺寸：总是标记 <paramref name="e"/>.Handled，
    /// 避免冒泡到顶部空白拖动逻辑导致位置被拖走；Windows 上以真实光标坐标发起原生缩放。
    /// </summary>
    public static void BeginResize(Window window, WindowEdge edge, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (window.WindowState != WindowState.Normal) return;
        if (OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var hwnd } && hwnd != IntPtr.Zero)
        {
            e.Pointer.Capture(null);
            if (GetCursorPos(out var pt))
            {
                _ = DefWindowProcW(hwnd, WmNcLButtonDown, new IntPtr(HitTestForEdge(edge)), MakeLParam(pt.X, pt.Y));
                return;
            }
        }
        window.BeginResizeDrag(edge, e);
    }

    private static int HitTestForEdge(WindowEdge edge) => edge switch
    {
        WindowEdge.NorthWest => HtTopLeft,
        WindowEdge.North => HtTop,
        WindowEdge.NorthEast => HtTopRight,
        WindowEdge.West => HtLeft,
        WindowEdge.East => HtRight,
        WindowEdge.SouthWest => HtBottomLeft,
        WindowEdge.South => HtBottom,
        WindowEdge.SouthEast => HtBottomRight,
        _ => 0
    };

    /// <summary>四边四角的缩放命中测试（物理像素）。未命中边界返回 0（交由窗口客户区或标题栏按钮继续处理）。</summary>
    public static int HitTestBorder(PixelRect window, PixelPoint point, uint dpi = 96)
    {
        if (window.Width <= 0 || window.Height <= 0) return 0;
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var edge = Math.Max(6, (int)Math.Round(6 * scale));
        var corner = Math.Max(14, (int)Math.Round(14 * scale));
        var x = point.X;
        var y = point.Y;
        if (x < window.X || x >= window.Right || y < window.Y || y >= window.Bottom) return 0;

        var inLeftCorner = x < window.X + corner;
        var inRightCorner = x >= window.Right - corner;
        var inTopCorner = y < window.Y + corner;
        var inBottomCorner = y >= window.Bottom - corner;

        if (inTopCorner && inLeftCorner) return HtTopLeft;
        if (inTopCorner && inRightCorner) return HtTopRight;
        if (inBottomCorner && inLeftCorner) return HtBottomLeft;
        if (inBottomCorner && inRightCorner) return HtBottomRight;

        if (y < window.Y + edge) return HtTop;
        if (y >= window.Bottom - edge) return HtBottom;
        if (x < window.X + edge) return HtLeft;
        if (x >= window.Right - edge) return HtRight;
        return 0;
    }

    /// <summary>
    /// 判断 <c>WM_WINDOWPOSCHANGING</c> 是否应清除移动与尺寸标志：
    /// 拖动调整尺寸或移动窗口期间拦住布局回流的 <c>SetWindowPlacement</c>；静止时拦住 Avalonia 对无边框 <c>WS_THICKFRAME</c> 窗口的虚增外框尺寸回写。
    /// <paramref name="dpiResize"/> 表示拖动中刚跨到缩放比例不同的显示器，<paramref name="expectedRect"/> 是系统建议矩形，与它一致的变更放行。
    /// </summary>
    public static bool ShouldSuppressWindowPosChange(bool inSizeMove, bool isSizing, bool isMoving,
        PixelRect expectedRect, PixelRect currentWindowRect, PixelSize phantomFrame,
        int wpX, int wpY, int wpCx, int wpCy, uint wpFlags, bool dpiResize = false)
    {
        if ((wpFlags & (SwpNoMove | SwpNoSize)) == (SwpNoMove | SwpNoSize)) return false;

        var nextX = (wpFlags & SwpNoMove) != 0 ? currentWindowRect.X : wpX;
        var nextY = (wpFlags & SwpNoMove) != 0 ? currentWindowRect.Y : wpY;
        var nextW = (wpFlags & SwpNoSize) != 0 ? currentWindowRect.Width : wpCx;
        var nextH = (wpFlags & SwpNoSize) != 0 ? currentWindowRect.Height : wpCy;

        if (inSizeMove && (isSizing || dpiResize))
            return nextX != expectedRect.X || nextY != expectedRect.Y || nextW != expectedRect.Width || nextH != expectedRect.Height;

        if (inSizeMove && isMoving)
        {
            if ((wpFlags & SwpNoSize) == 0 && (wpCx != currentWindowRect.Width || wpCy != currentWindowRect.Height)) return true;
            if ((wpFlags & SwpNoMove) == 0 && (wpX != expectedRect.X || wpY != expectedRect.Y)) return true;
            return false;
        }

        if (!inSizeMove && (wpFlags & SwpNoSize) == 0 && (wpFlags & SwpNoActivate) != 0 && phantomFrame.Width > 0 && phantomFrame.Height > 0)
        {
            var samePos = (wpFlags & SwpNoMove) != 0 || (wpX == currentWindowRect.X && wpY == currentWindowRect.Y);
            if (!samePos) return false;
            var wDelta = wpCx - currentWindowRect.Width;
            var hDelta = wpCy - currentWindowRect.Height;
            var wMatches = wDelta >= Math.Max(1, phantomFrame.Width - 2) && wDelta <= phantomFrame.Width + 2;
            var hMatches = hDelta >= Math.Max(1, phantomFrame.Height - 2) && hDelta <= phantomFrame.Height + 2;
            if (wMatches && hDelta >= 0 && hDelta <= phantomFrame.Height + 2) return true;
            if (hMatches && wDelta >= 0 && wDelta <= phantomFrame.Width + 2) return true;
        }
        return false;
    }

    private static IntPtr Hook(HookState state, IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WmNcHitTest:
            {
                if (IsZoomed(hwnd) || IsIconic(hwnd)) return IntPtr.Zero;
                if (!GetWindowRect(hwnd, out var wr)) return IntPtr.Zero;
                var pt = new PixelPoint((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF));
                var rect = new PixelRect(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
                var ht = HitTestBorder(rect, pt, GetDpiForWindow(hwnd));
                if (ht != 0)
                {
                    handled = true;
                    return new IntPtr(ht);
                }
                return IntPtr.Zero;
            }
            case WmEnterSizeMove:
                state.InSizeMove = true;
                state.Mode = SizeMoveMode.None;
                state.DpiResize = false;
                return IntPtr.Zero;
            case WmExitSizeMove:
                state.InSizeMove = false;
                state.Mode = SizeMoveMode.None;
                state.DpiResize = false;
                return IntPtr.Zero;
            case WmDpiChanged:
                // 拖动中跨到缩放比例不同的显示器：系统给出按新比例换算的建议矩形，Avalonia 随后按它调整窗口，
                // 拖动循环也按这个尺寸继续移动；直到下一次 WM_MOVING／WM_SIZING 都以它为期望矩形。
                if (state.InSizeMove && lParam != IntPtr.Zero)
                {
                    var r = Marshal.PtrToStructure<Rect32>(lParam);
                    state.ExpectedRect = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                    state.DpiResize = true;
                }
                return IntPtr.Zero;
            case WmSizing:
                if (lParam != IntPtr.Zero)
                {
                    var r = Marshal.PtrToStructure<Rect32>(lParam);
                    state.Mode = SizeMoveMode.Sizing;
                    state.DpiResize = false;
                    state.ExpectedRect = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                }
                return IntPtr.Zero;
            case WmMoving:
                if (lParam != IntPtr.Zero)
                {
                    var r = Marshal.PtrToStructure<Rect32>(lParam);
                    state.Mode = SizeMoveMode.Moving;
                    state.DpiResize = false;
                    state.ExpectedRect = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                }
                return IntPtr.Zero;
            case WmWindowPosChanging:
            {
                if (lParam == IntPtr.Zero || IsZoomed(hwnd) || IsIconic(hwnd)) return IntPtr.Zero;
                if (!GetWindowRect(hwnd, out var wr)) return IntPtr.Zero;
                var wp = Marshal.PtrToStructure<WindowPos>(lParam);
                var current = new PixelRect(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
                var phantom = PhantomFrameSize(hwnd);
                if (ShouldSuppressWindowPosChange(state.InSizeMove, state.Mode == SizeMoveMode.Sizing, state.Mode == SizeMoveMode.Moving,
                        state.ExpectedRect, current, phantom, wp.x, wp.y, wp.cx, wp.cy, wp.flags, state.DpiResize))
                {
                    wp.flags |= SwpNoMove | SwpNoSize;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
                return IntPtr.Zero;
            }
            case WmNcCalcSize:
            {
                if (wParam == IntPtr.Zero || !IsZoomed(hwnd)) return IntPtr.Zero;
                var style = (uint)GetWindowLong(hwnd, -16);
                // 与 Avalonia 计算最大化位置时相同：去掉标题栏样式后的边框厚度，按窗口当前 DPI。
                var frame = new Rect32();
                if (!AdjustWindowRectExForDpi(ref frame, style & ~Caption, false, 0, GetDpiForWindow(hwnd))) return IntPtr.Zero;
                var client = Marshal.PtrToStructure<Rect32>(lParam);
                var inset = Inset(new PixelRect(client.Left, client.Top, client.Right - client.Left, client.Bottom - client.Top),
                    new Thickness(-frame.Left, -frame.Top, frame.Right, frame.Bottom));
                Marshal.StructureToPtr(new Rect32 { Left = inset.X, Top = inset.Y, Right = inset.Right, Bottom = inset.Bottom }, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }
            default:
                return IntPtr.Zero;
        }
    }

    private static PixelSize PhantomFrameSize(IntPtr hwnd)
    {
        var style = (uint)GetWindowLong(hwnd, -16);
        var exStyle = (uint)GetWindowLong(hwnd, -20);
        var frame = new Rect32();
        if (!AdjustWindowRectExForDpi(ref frame, style, false, exStyle, GetDpiForWindow(hwnd))) return default;
        return new PixelSize(Math.Max(0, frame.Right - frame.Left), Math.Max(0, frame.Bottom - frame.Top));
    }

    private static IntPtr MakeLParam(int x, int y) => new(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    /// <summary>把窗口矩形按四边的边框厚度（物理像素）向内收，得到最大化时的客户区。</summary>
    public static PixelRect Inset(PixelRect window, Thickness frame)
    {
        var left = window.X + (int)frame.Left;
        var top = window.Y + (int)frame.Top;
        var right = window.Right - (int)frame.Right;
        var bottom = window.Bottom - (int)frame.Bottom;
        return new PixelRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AdjustWindowRectExForDpi(ref Rect32 rect, uint style, bool menu, uint exStyle, uint dpi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);
}
