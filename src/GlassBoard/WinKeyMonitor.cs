using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace GlassBoard;

/// <summary>
/// 接管任务栏时拦截单独按下的 Win 键（含左右两个），把 Windows 开始菜单换成 Dock 的应用面板。
/// 只拦「Win 单按」：Win+E / Win+R 这类组合仍按原样传给系统。
/// 关键点：钩子跑在**独立后台线程**的自己的消息循环里，
/// 绝不能挂在 WPF 界面线程上——界面一卡，全局键盘会跟着卡死（表现为「打不了字」）。
/// </summary>
public static class WinKeyMonitor
{
	private const int WH_KEYBOARD_LL = 13;

	private const int WM_KEYDOWN = 0x0100;

	private const int WM_KEYUP = 0x0101;

	private const int WM_SYSKEYDOWN = 0x0104;

	private const int WM_SYSKEYUP = 0x0105;

	private const uint WM_QUIT = 0x0012;

	private const int VK_LWIN = 0x5B;

	private const int VK_RWIN = 0x5C;

	[StructLayout(LayoutKind.Sequential)]
	private struct MSG
	{
		public IntPtr hwnd;

		public uint message;

		public IntPtr wParam;

		public IntPtr lParam;

		public uint time;

		public int ptX;

		public int ptY;
	}

	private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

	[StructLayout(LayoutKind.Sequential)]
	private struct KBDLLHOOKSTRUCT
	{
		public int vkCode;

		public int scanCode;

		public int flags;

		public int time;

		public IntPtr dwExtraInfo;
	}

	[DllImport("user32.dll", SetLastError = true)]
	private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool UnhookWindowsHookEx(IntPtr hhk);

	[DllImport("user32.dll")]
	private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

	[DllImport("user32.dll")]
	private static extern bool TranslateMessage(ref MSG lpMsg);

	[DllImport("user32.dll")]
	private static extern IntPtr DispatchMessage(ref MSG lpMsg);

	[DllImport("user32.dll")]
	private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

	[DllImport("kernel32.dll")]
	private static extern uint GetCurrentThreadId();

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr GetModuleHandle(string lpModuleName);

	private static readonly IntPtr WinMark = (IntPtr)(-1);

	private static HookProc proc;

	private static Thread thread;

	private static uint threadId;

	private static volatile bool running;

	private static IntPtr hook = IntPtr.Zero;

	private static Action onWinKey;

	private static bool winDown;

	private static bool comboUsed;

	private static bool synthesized;

	private static bool pending;

	private static readonly object gate = new object();

	public static bool Enabled
	{
		get
		{
			return thread != null;
		}
	}

	/// <summary>开/关拦截。action 在 UI 线程被调用（单独按 Win 键时）。</summary>
	public static void SetEnabled(bool enabled, Action action)
	{
		lock (gate)
		{
			try
			{
				if (enabled)
				{
					onWinKey = action;
					ClearStuck();
					if (thread != null)
					{
						return;
					}
					running = true;
					thread = new Thread(HookThread)
					{
						IsBackground = true,
						Name = "GlassBoard.WinKeyHook"
					};
					thread.Start();
				}
				else
				{
					onWinKey = null;
					ClearStuck();
					if (thread != null)
					{
						running = false;
						if (threadId != 0)
						{
							PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
						}
						thread.Join(1200);
						// 极端情况下线程没退干净：钩子已经不可用也无所谓，下次启用会重新建。
						thread = null;
						threadId = 0;
						hook = IntPtr.Zero;
					}
				}
			}
			catch (Exception ex)
			{
				Store.LogError("WinKeyMonitor.SetEnabled", ex);
			}
		}
	}

	private static void HookThread()
	{
		try
		{
			threadId = GetCurrentThreadId();
			proc = Hook;
			hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0u);
			Store.Trace("WINKEY hook installed=" + (hook != IntPtr.Zero) + " tid=" + threadId + " err=" + Marshal.GetLastWin32Error());
			if (hook == IntPtr.Zero)
			{
				running = false;
				return;
			}
			MSG msg;
			while (running && GetMessage(out msg, IntPtr.Zero, 0u, 0u) > 0)
			{
				TranslateMessage(ref msg);
				DispatchMessage(ref msg);
			}
		}
		catch (Exception ex)
		{
			Store.LogError("WinKeyMonitor.HookThread", ex);
		}
		finally
		{
			try
			{
				if (hook != IntPtr.Zero)
				{
					UnhookWindowsHookEx(hook);
					hook = IntPtr.Zero;
				}
			}
			catch
			{
			}
			proc = null;
			Store.Trace("WINKEY hook removed");
		}
	}

	[DllImport("user32.dll")]
	private static extern void keybd_event(byte bVk, byte bScan, int dwFlags, IntPtr dwExtraInfo);

	private static IntPtr Hook(int nCode, IntPtr wParam, IntPtr lParam)
	{
		if (nCode != 0)
		{
			return CallNextHookEx(hook, nCode, wParam, lParam);
		}
		try
		{
			int message = (int)wParam;
			KBDLLHOOKSTRUCT info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
			// 我们自己 SendWin 出来的合成事件不再处理（用私有标记识别），否则会递归套娃。
			// 注意别用「注入标志」判断：那样会把别的程序/测试脚本发的按键也当自己人。
			if (info.dwExtraInfo == WinMark)
			{
				return CallNextHookEx(hook, nCode, wParam, lParam);
			}
			int vk = info.vkCode;
			if (vk == VK_LWIN || vk == VK_RWIN)
			{
				if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
				{
					// 按下 Win：整条消息吞掉，不让系统进入「Win 一直按着」的状态。
					// 之前只吞松开、不吞按下，系统会以为 Win 还按着，之后打的每个键
					// 都被当成 Win+字母 快捷键，表现就是「不能打字」。
					winDown = true;
					comboUsed = false;
					synthesized = false;
					return (IntPtr)1;
				}
				if (message == WM_KEYUP || message == WM_SYSKEYUP)
				{
					bool alone = winDown && !comboUsed;
					bool wasSynth = synthesized;
					winDown = false;
					comboUsed = false;
					synthesized = false;
					if (alone)
					{
						// 单按 Win：开始菜单不弹，改成召出 Dock 应用面板。
						Fire();
					}
					else if (wasSynth)
					{
						// 组合键用完了，补一个合成的 Win 松开，让系统状态归位。
						SendWin(up: true, right: vk == VK_RWIN);
					}
					return (IntPtr)1;
				}
				return (IntPtr)1;
			}
			if (winDown && (message == WM_KEYDOWN || message == WM_SYSKEYDOWN) && !comboUsed)
			{
				// Win 按着又按了别的键 → Win+字母 组合：先补一个合成的 Win 按下，
				// 让系统真的把 Win 当修饰键，组合键（Win+E、Win+R 等）照常生效。
				comboUsed = true;
				synthesized = true;
				SendWin(up: false, right: false);
			}
			return CallNextHookEx(hook, nCode, wParam, lParam);
		}
		catch
		{
			return CallNextHookEx(hook, nCode, wParam, lParam);
		}
	}

	private static void SendWin(bool up, bool right)
	{
		try
		{
			// KEYEVENTF_EXTENDEDKEY = 0x01，KEYEVENTF_KEYUP = 0x02
			int flags = (up ? 2 : 0) | (right ? 1 : 0);
			keybd_event((byte)(right ? VK_RWIN : VK_LWIN), 0, flags, WinMark);
		}
		catch
		{
		}
	}

	/// <summary>
	/// 自愈：把可能残留在「按下」状态的 Win 键补一个松开。
	/// 一旦系统以为 Win 一直按着，之后所有按键都会被当成 Win+字母 快捷键，
	/// 表现就是全系统打不了字——所以启用/停用钩子时都先清一遍。
	/// </summary>
	private static void ClearStuck()
	{
		try
		{
			SendWin(up: true, right: false);
			SendWin(up: true, right: true);
		}
		catch
		{
		}
	}

	private static void Fire()
	{
		Action action = onWinKey;
		if (action == null || pending)
		{
			return;
		}
		pending = true;
		// 钩子回调里不能做重活（会卡全局键盘），丢回 UI 线程再执行。
		Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher;
		if (dispatcher == null)
		{
			pending = false;
			return;
		}
		dispatcher.BeginInvoke((Action)delegate
		{
			pending = false;
			try
			{
				action();
			}
			catch (Exception ex)
			{
				Store.LogError("WinKeyMonitor.Action", ex);
			}
		});
	}
}
