using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassBoard;

// 任务栏按钮镜像：直接读取 Windows 任务栏工具栏（MSTaskListWClass）里的按钮，
// 让 Dock 的「正在运行的程序」与任务栏一一对应（数量、顺序、图标全部一致）。
// 只做读取与点击转发，不修改任务栏任何状态；读取失败时调用方回退到窗口枚举。
public static class TaskbarButtons
{
	public sealed class Item
	{
		public string Text;
		public Rectangle ScreenRect;
		public int Order;
	}

	private const uint WM_USER_BASE = 0x400u;
	private const uint TB_BUTTONCOUNT = 0x418u;
	private const uint TB_GETITEMRECT = 0x41Du;
	private const uint TB_GETBUTTONTEXTW = 0x44Bu;
	private const int MEM_COMMIT = 0x1000;
	private const int MEM_RESERVE = 0x2000;
	private const int PAGE_READWRITE = 0x04;
	private const int PROCESS_VM_OPERATION = 0x0008;
	private const int PROCESS_VM_READ = 0x0010;
	private const int PROCESS_VM_WRITE = 0x0020;

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr FindWindow(string cls, string title);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

	[DllImport("user32.dll")]
	private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

	[DllImport("kernel32.dll")]
	private static extern IntPtr OpenProcess(int access, bool inherit, uint pid);

	[DllImport("kernel32.dll")]
	private static extern bool CloseHandle(IntPtr handle);

	[DllImport("kernel32.dll")]
	private static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, int size, int type, int protect);

	[DllImport("kernel32.dll")]
	private static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, int size, int type);

	[DllImport("kernel32.dll")]
	private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, IntPtr buffer, int size, out int read);

	[DllImport("user32.dll")]
	private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

	[DllImport("user32.dll")]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll")]
	private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);

	[StructLayout(LayoutKind.Sequential)]
	private struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);

	private static readonly Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>();
	private static readonly object cacheGate = new object();

	// 上一次读取结果（Render 线程与 UI 线程共用，读到的都是不可变快照）。
	private static List<Item> last;
	private static List<Item> cached;
	private static int cachedTick = int.MinValue;

	// 1.2 秒节流：任务栏结构变化很慢，避免每次签名比对都去读一次远程进程内存。
	public static List<Item> Snapshot()
	{
		int tick = Environment.TickCount;
		if (cached != null && tick - cachedTick >= 0 && tick - cachedTick < 1200)
		{
			return cached;
		}
		List<Item> list = new List<Item>();
		try
		{
			ReadToolbar(FindPrimaryToolbar(), list);
			EnumWindows((IntPtr hWnd, IntPtr lParam) =>
			{
				StringBuilder cls = new StringBuilder(128);
				GetClassName(hWnd, cls, cls.Capacity);
				if (cls.ToString().Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
				{
					ReadToolbar(FindToolbarOf(hWnd), list);
				}
				return true;
			}, IntPtr.Zero);
		}
		catch
		{
		}
		last = list;
		cached = list;
		cachedTick = tick;
		return list;
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetClassName(IntPtr hWnd, StringBuilder cls, int max);

	private static IntPtr FindPrimaryToolbar()
	{
		IntPtr tray = FindWindow("Shell_TrayWnd", null);
		return FindToolbarOf(tray);
	}

	private static IntPtr FindToolbarOf(IntPtr tray)
	{
		if (tray == IntPtr.Zero)
		{
			return IntPtr.Zero;
		}
		IntPtr rebar = FindWindowEx(tray, IntPtr.Zero, "ReBarWindow32", null);
		IntPtr taskSw = FindWindowEx((rebar != IntPtr.Zero) ? rebar : tray, IntPtr.Zero, "MSTaskSwWClass", null);
		IntPtr list = FindWindowEx((taskSw != IntPtr.Zero) ? taskSw : ((rebar != IntPtr.Zero) ? rebar : tray), IntPtr.Zero, "MSTaskListWClass", null);
		return list;
	}

	private static void ReadToolbar(IntPtr toolbar, List<Item> into)
	{
		if (toolbar == IntPtr.Zero)
		{
			return;
		}
		uint pid;
		GetWindowThreadProcessId(toolbar, out pid);
		if (pid == 0u)
		{
			return;
		}
		IntPtr proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
		if (proc == IntPtr.Zero)
		{
			return;
		}
		IntPtr remote = VirtualAllocEx(proc, IntPtr.Zero, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
		try
		{
			if (remote == IntPtr.Zero)
			{
				return;
			}
			int count = (int)SendMessage(toolbar, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero);
			if (count <= 0 || count > 200)
			{
				return;
			}
			for (int i = 0; i < count; i++)
			{
				RECT rect = default(RECT);
				if (SendMessage(toolbar, TB_GETITEMRECT, (IntPtr)i, remote) == IntPtr.Zero)
				{
					continue;
				}
				if (!ReadStruct(proc, remote, ref rect))
				{
					continue;
				}
				Point origin = default(Point);
				origin.X = rect.Left;
				origin.Y = rect.Top;
				ClientToScreen(toolbar, ref origin);
				Rectangle screen = new Rectangle(origin.X, origin.Y, Math.Max(1, rect.Right - rect.Left), Math.Max(1, rect.Bottom - rect.Top));
				if (screen.Width <= 0 || screen.Height <= 0)
				{
					continue;
				}
				string text = ReadText(toolbar, proc, remote, i);
				into.Add(new Item
				{
					Text = text,
					ScreenRect = screen,
					Order = into.Count
				});
			}
		}
		finally
		{
			if (remote != IntPtr.Zero)
			{
				VirtualFreeEx(proc, remote, 0, 0x8000);
			}
			CloseHandle(proc);
		}
	}

	private static bool ReadStruct(IntPtr proc, IntPtr remote, ref RECT rect)
	{
		IntPtr local = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(RECT)));
		try
		{
			int read;
			if (!ReadProcessMemory(proc, remote, local, Marshal.SizeOf(typeof(RECT)), out read) || read <= 0)
			{
				return false;
			}
			rect = (RECT)Marshal.PtrToStructure(local, typeof(RECT));
			return true;
		}
		finally
		{
			Marshal.FreeHGlobal(local);
		}
	}

	private static string ReadText(IntPtr toolbar, IntPtr proc, IntPtr remote, int index)
	{
		try
		{
			IntPtr len = SendMessage(toolbar, TB_GETBUTTONTEXTW, (IntPtr)index, remote);
			if ((long)len <= 0)
			{
				return "";
			}
			IntPtr local = Marshal.AllocHGlobal(2048);
			try
			{
				int read;
				if (!ReadProcessMemory(proc, remote, local, 2048, out read) || read <= 0)
				{
					return "";
				}
				string text = Marshal.PtrToStringUni(local) ?? "";
				return text.Trim();
			}
			finally
			{
				Marshal.FreeHGlobal(local);
			}
		}
		catch
		{
			return "";
		}
	}

	// 任务栏按钮图标：直接截取任务栏该按钮的屏幕区域（任务栏被隐藏时返回 null，调用方用兜底图标）。
	public static ImageSource Icon(Item item)
	{
		if (item == null)
		{
			return null;
		}
		string key = item.Text + "|" + item.ScreenRect.X + "," + item.ScreenRect.Y + "," + item.ScreenRect.Width + "," + item.ScreenRect.Height;
		lock (cacheGate)
		{
			ImageSource cached;
			if (iconCache.TryGetValue(key, out cached))
			{
				return cached;
			}
		}
		try
		{
			Rectangle rect = item.ScreenRect;
			int side = Math.Min(rect.Width, rect.Height);
			if (side < 8)
			{
				return null;
			}
			int pad = Math.Max(2, side / 8);
			using (Bitmap bmp = new Bitmap(side, side))
			{
				using (Graphics g = Graphics.FromImage(bmp))
				{
					g.CopyFromScreen(rect.X + (rect.Width - side) / 2, rect.Y + (rect.Height - side) / 2, 0, 0, new Size(side, side));
				}
				// 去掉任务栏底色边距，让图标更干净
				Rectangle inner = new Rectangle(pad, pad, side - pad * 2, side - pad * 2);
				using (Bitmap cropped = bmp.Clone(inner, bmp.PixelFormat))
				{
					BitmapSource source = ToSource(cropped);
					lock (cacheGate)
					{
						if (iconCache.Count > 128)
						{
							iconCache.Clear();
						}
						iconCache[key] = source;
					}
					return source;
				}
			}
		}
		catch
		{
			return null;
		}
	}

	private static BitmapSource ToSource(Bitmap bmp)
	{
		IntPtr hBitmap = bmp.GetHbitmap();
		try
		{
			BitmapSource source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
			source.Freeze();
			return source;
		}
		finally
		{
			DeleteObject(hBitmap);
		}
	}

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(IntPtr obj);

	// 点击：转发到真实任务栏按钮的位置（左键单击），行为与点任务栏完全一致。
	public static bool Click(Item item)
	{
		if (item == null)
		{
			return false;
		}
		Rectangle rect = item.ScreenRect;
		int x = rect.X + rect.Width / 2;
		int y = rect.Y + rect.Height / 2;
		try
		{
			SetCursorPos(x, y);
			System.Threading.Thread.Sleep(60);
			mouse_event(0x0002u, 0u, 0u, 0u, IntPtr.Zero);
			System.Threading.Thread.Sleep(30);
			mouse_event(0x0004u, 0u, 0u, 0u, IntPtr.Zero);
			return true;
		}
		catch
		{
			return false;
		}
	}

	public static Item Find(string key)
	{
		List<Item> list = last;
		if (list == null)
		{
			return null;
		}
		foreach (Item item in list)
		{
			if (string.Equals(Key(item), key, StringComparison.Ordinal))
			{
				return item;
			}
		}
		return null;
	}

	public static string Key(Item item)
	{
		return "taskbar:" + item.Order + ":" + item.Text;
	}

	// 显示名：去掉任务栏分组后缀「- N 个运行窗口」。
	public static string CleanName(string text)
	{
		string value = text ?? "";
		int idx = value.LastIndexOf(" - ", StringComparison.Ordinal);
		if (idx > 0 && value.EndsWith("个运行窗口", StringComparison.Ordinal))
		{
			value = value.Substring(0, idx).Trim();
		}
		return value;
	}
}
