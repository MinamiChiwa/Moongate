using System.Runtime.CompilerServices;
using Avalonia.Controls;

namespace MabiTool.Desktop.Shell;

/// <summary>
/// 窗口消息钩子的短路分发：Avalonia 的 <see cref="Win32Properties.AddWndProcHookCallback"/> 直接用多播委托合并回调，
/// 后注册的回调即使未处理消息也会用 <see cref="IntPtr.Zero"/> 覆盖前面已标 <c>handled = true</c> 的返回值
/// （例如 <c>WM_NCHITTEST</c> 命中值被覆盖为 <c>HTNOWHERE</c>）。每个窗口只挂一次基础委托，按顺序调用并在首个 <c>handled = true</c> 时立即返回。
/// </summary>
internal static class Win32WndProc
{
    private static readonly ConditionalWeakTable<TopLevel, List<Win32Properties.CustomWndProcHookCallback>> Hooks = new();

    public static void Add(TopLevel topLevel, Win32Properties.CustomWndProcHookCallback handler)
    {
        if (!Hooks.TryGetValue(topLevel, out var list))
        {
            list = [];
            Hooks.Add(topLevel, list);
            Win32Properties.AddWndProcHookCallback(topLevel, (nint hwnd, uint message, nint wParam, nint lParam, ref bool handled) =>
                Dispatch(list, hwnd, message, wParam, lParam, ref handled));
        }
        list.Add(handler);
    }

    internal static IntPtr Dispatch(IReadOnlyList<Win32Properties.CustomWndProcHookCallback> handlers,
        nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        for (var i = 0; i < handlers.Count; i++)
        {
            var result = handlers[i](hwnd, message, wParam, lParam, ref handled);
            if (handled) return result;
        }
        return IntPtr.Zero;
    }
}
