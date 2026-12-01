using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace GlassBoard
{
	// 读取 Windows 任务栏 ^ 面板（显示隐藏的图标）里的真实图标清单。
	// 数据来源：explorer.exe 的 NotifyIconOverflowWindow 里的 ToolbarWindow32，
	// 每个按钮的 dwData 指向 explorer 进程内的 TRAYDATA（含 NOTIFYICONDATA 的 hWnd 与 uID）。
	// 用 (hWnd, uID) 反查进程，就能得到和 ^ 面板完全一致的条目顺序与数量。
	public static class TrayOverflow
	{
		public class Item
		{
			public IntPtr WindowHandle;
			public uint Id;
			public uint CallbackMessage;
			public int ProcessId;
			public string ExePath;
			public string Title;
		}

		[DllImport("user32.dll")]
		private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

		[DllImport("user32.dll")]
		private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int count);

		[DllImport("user32.dll", CharSet = CharSet.Auto)]
		private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

		[DllImport("user32.dll")]
		private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

		[DllImport("kernel32.dll")]
		private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

		[DllImport("kernel32.dll")]
		private static extern bool CloseHandle(IntPtr handle);

		[DllImport("kernel32.dll")]
		private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, int size, int type, int protect);

		[DllImport("kernel32.dll")]
		private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, int size, int type);

		[DllImport("kernel32.dll")]
		private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, IntPtr buffer, int size, out int read);

		private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

		private const int TbGetButton = 0x417;

		private const int TbButtonCount = 0x418;

		private const int TbButtonStructSize = 0x41E;

		private const int TbButtonSizeX64 = 32;

		public static List<Item> Read()
		{
			List<Item> items = new List<Item>();
			IntPtr toolbar = FindOverflowToolbar();
			if (toolbar == IntPtr.Zero)
			{
				return items;
			}
			uint pid = 0u;
			GetWindowThreadProcessId(toolbar, out pid);
			if (pid == 0u)
			{
				return items;
			}
			IntPtr process = OpenProcess(0x0008 | 0x0010 | 0x0020, false, (int)pid);
			if (process == IntPtr.Zero)
			{
				return items;
			}
			IntPtr remote = IntPtr.Zero;
			IntPtr local = IntPtr.Zero;
			try
			{
				remote = VirtualAllocEx(process, IntPtr.Zero, 0x1000, 0x3000, 4);
				local = Marshal.AllocHGlobal(0x400);
				if (remote == IntPtr.Zero || local == IntPtr.Zero)
				{
					return items;
				}
				SendMessage(toolbar, TbButtonStructSize, new IntPtr(TbButtonSizeX64), IntPtr.Zero);
				int count = (int)(long)SendMessage(toolbar, TbButtonCount, IntPtr.Zero, IntPtr.Zero);
				for (int i = 0; i < count && i < 64; i++)
				{
					SendMessage(toolbar, TbGetButton, new IntPtr(i), remote);
					int read = 0;
					if (!ReadProcessMemory(process, remote, local, TbButtonSizeX64, out read))
					{
						continue;
					}
					long trayData = Marshal.ReadInt64(local, 16);
					if (trayData == 0L)
					{
						continue;
					}
					if (!ReadProcessMemory(process, new IntPtr(trayData), local, 320, out read))
					{
						continue;
					}
					Item item = new Item();
					item.WindowHandle = Marshal.ReadIntPtr(local, 0);
					item.Id = (uint)Marshal.ReadInt32(local, 8);
					item.CallbackMessage = (uint)Marshal.ReadInt32(local, 12);
					if (item.WindowHandle == IntPtr.Zero)
					{
						continue;
					}
					uint owner = 0u;
					GetWindowThreadProcessId(item.WindowHandle, out owner);
					if (owner == 0u && item.ProcessId == 0)
					{
						// 句柄已经失效（窗口被销毁/pid 0），按真实面板的规则直接丢掉
						continue;
					}
					item.ProcessId = (int)owner;
					item.ExePath = ProcessPath(item.ProcessId);
					item.Title = (string.IsNullOrEmpty(item.ExePath) ? ("进程 " + item.ProcessId) : System.IO.Path.GetFileNameWithoutExtension(item.ExePath));
					// 同一个进程注册的多个托盘图标只留一个，避免自己重复占格
					bool duplicated = false;
					for (int k = 0; k < items.Count; k++)
					{
						if (items[k].ProcessId == item.ProcessId)
						{
							duplicated = true;
							break;
						}
					}
					if (!duplicated)
					{
						items.Add(item);
					}
				}
			}
			catch (Exception ex)
			{
				Store.Log(ex);
			}
			finally
			{
				if (local != IntPtr.Zero)
				{
					Marshal.FreeHGlobal(local);
				}
				if (remote != IntPtr.Zero)
				{
					VirtualFreeEx(process, remote, 0, 0x8000);
				}
				CloseHandle(process);
			}
			return items;
		}

		[DllImport("user32.dll")]
		private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

		[DllImport("user32.dll")]
		private static extern bool SetForegroundWindow(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern bool ShowWindow(IntPtr hWnd, int cmd);

		[DllImport("user32.dll")]
		private static extern bool IsWindowVisible(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern bool IsIconic(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern bool AllowSetForegroundWindow(int pid);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

		// 点托盘图标的效果：托盘程序的主窗口通常被隐藏/最小化，甚至挂在另一个进程上，
		// 所以先按 pid 把能用的顶层窗口找出来还原并置前；找不到再给托盘图标本身的
		// 回调消息发一次左键释放，让程序自己按它注册的行为处理（大多数就是弹出主界面）。
		public static bool Activate(Item item)
		{
			if (item == null)
			{
				return false;
			}
			if (IsWeChat(item))
			{
				return ActivateWeChat(item);
			}
			if (IsSteam(item))
			{
				return ActivateSteam(item);
			}
			if (ActivateProcess(item.ProcessId))
			{
				return true;
			}
			if (item.WindowHandle != IntPtr.Zero && item.CallbackMessage != 0u)
			{
				// 托盘主程序常常是另一个进程（火绒 HipsTray → HipsMain），先让托盘自己响应点击，
				// 等它把主界面拉起来后，再把同目录里刚冒出来的窗口置前。
				PostMessage(item.WindowHandle, (int)item.CallbackMessage, new IntPtr((long)(int)item.Id), new IntPtr(0x202L));
				PostMessage(item.WindowHandle, (int)item.CallbackMessage, new IntPtr((long)(int)item.Id), new IntPtr(0x201L));
				System.Threading.Thread.Sleep(420);
				ActivateSameFolder(item.ExePath);
				return true;
			}
			return false;
		}

		// 微信 4.0（Qt 多进程 + 托盘驻留）：主窗关到托盘后，它对自己的托盘窗口回调消息
		// 完全不响应（实测 PostMessage 左键按下/抬起无任何反应），外部 ShowWindow 也只能
		// 唤醒 Win32 壳（标题栏能动、聊天区点不动的"半死窗口"）。可靠路径等价于用户点
		// 微信托盘图标：weixin:// 协议唤起（实测 100ms 内主窗恢复可见）→ Ctrl+Alt+W 热键
		// → 单实例启动转发（同 Weixin.exe 第二次启动会把已有实例的主窗叫出来）。
		private static bool IsWeChat(Item item)
		{
			if (item == null)
			{
				return false;
			}
			string path = item.ExePath ?? "";
			if (path.IndexOf("Weixin", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("WeChat", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
			return false;
		}

		private static bool ActivateWeChat(Item item)
		{
			IntPtr existing = FindWeChatMain();
			if (existing != IntPtr.Zero)
			{
				Store.Trace("TRAYACT wechat already-visible hwnd=" + existing.ToInt64());
				ShowWindow(existing, 9);
				SetForegroundWindow(existing);
				return true;
			}
			Store.Trace("TRAYACT wechat protocol wake");
			try
			{
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("weixin://") { UseShellExecute = true });
			}
			catch (Exception ex)
			{
				Store.LogError("TrayOverflow.WechatProtocol", ex);
			}
			if (WaitWeChatMain(3000))
			{
				return true;
			}
			// 协议没起来：Ctrl+Alt+W（微信自己注册的全局热键，等效托盘点击）。
			// WeType（微信输入法）在跑时热键会误触语音输入，跳过。
			if (!WeTypeRunning())
			{
				Store.Trace("TRAYACT wechat protocol failed → hotkey");
				keybd_event(0x11, 0, 0u, UIntPtr.Zero);
				keybd_event(0x12, 0, 0u, UIntPtr.Zero);
				System.Threading.Thread.Sleep(30);
				keybd_event(0x57, 0, 0u, UIntPtr.Zero);
				System.Threading.Thread.Sleep(60);
				keybd_event(0x57, 0, 2u, UIntPtr.Zero);
				keybd_event(0x12, 0, 2u, UIntPtr.Zero);
				keybd_event(0x11, 0, 2u, UIntPtr.Zero);
				if (WaitWeChatMain(2500))
				{
					return true;
				}
			}
			Store.Trace("TRAYACT wechat hotkey failed → launch forward");
			try
			{
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.ExePath) { UseShellExecute = true });
			}
			catch (Exception ex)
			{
				Store.LogError("TrayOverflow.WechatLaunch", ex);
			}
			if (WaitWeChatMain(3000))
			{
				return true;
			}
			return true;
		}

		private static bool IsSteam(Item item)
		{
			if (item == null)
			{
				return false;
			}
			string path = item.ExePath ?? "";
			return (path.IndexOf("\\Steam\\", StringComparison.OrdinalIgnoreCase) >= 0 && (path.IndexOf("steam.exe", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("steamwebhelper", StringComparison.OrdinalIgnoreCase) >= 0));
		}

		// Steam 主窗的真正宿主是 steamwebhelper.exe，全隐藏时窗口不会响应回调消息，
		// 官方协议 steam://open/main 等价于点 Steam 托盘图标（实测 150ms 内还原主窗）。
		// 唤醒逻辑统一走 RunningWindows，避免两处维护同一套 Steam 特例。
		private static bool ActivateSteam(Item item)
		{
			Store.Trace("TRAYACT steam wake via RunningWindows");
			return RunningWindows.ActivateSteamAppPublic();
		}

		// 轮询等微信主窗变可见（Qt 窗口恢复是异步的，协议唤起约 100ms 生效）
		private static bool WaitWeChatMain(int timeoutMs)
		{
			int waited = 0;
			while (waited < timeoutMs)
			{
				System.Threading.Thread.Sleep(100);
				waited += 100;
				IntPtr handle = FindWeChatMain();
				if (handle != IntPtr.Zero)
				{
					Store.Trace("TRAYACT wechat restored hwnd=" + handle.ToInt64() + " after=" + waited + "ms");
					ShowWindow(handle, 9);
					SetForegroundWindow(handle);
					return true;
				}
			}
			return false;
		}

		// 找微信已可见的主窗：按进程路径（D:\...\Tencent\Weixin\Weixin.exe）匹配，
			// 不依赖固定的窗口类名；用面积阈值排除登录小窗/托盘消息窗。
		private static IntPtr FindWeChatMain()
		{
			IntPtr found = IntPtr.Zero;
			try
			{
				EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
				{
					if (!IsWindowVisible(hWnd))
					{
						return true;
					}
					RECT rect;
					if (!GetWindowRect(hWnd, out rect) || rect.Right - rect.Left < 400 || rect.Bottom - rect.Top < 300)
					{
						return true;
					}
					uint owner = 0u;
					GetWindowThreadProcessId(hWnd, out owner);
					if (owner == 0u)
					{
						return true;
					}
					string path = ProcessPath((int)owner);
					if (path == null)
					{
						return true;
					}
					if (path.IndexOf("Weixin", StringComparison.OrdinalIgnoreCase) < 0 && path.IndexOf("WeChat", StringComparison.OrdinalIgnoreCase) < 0)
					{
						return true;
					}
					found = hWnd;
					return false;
				}, IntPtr.Zero);
			}
			catch (Exception ex)
			{
				Store.Log(ex);
			}
			return found;
		}

		private static bool WeTypeRunning()
		{
			try
			{
				return System.Diagnostics.Process.GetProcessesByName("WeType").Length > 0;
			}
			catch
			{
				return false;
			}
		}

		[DllImport("user32.dll")]
		private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

		[DllImport("user32.dll")]
		private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

		// 右键：让托盘程序自己弹它注册的那份菜单（等价系统 ^ 面板里右键图标）。
		// 托盘程序收到回调消息后一般会用当前鼠标位置 TrackPopupMenu，所以坐标天然落在图标处。
		public static bool ShowMenu(Item item)
		{
			if (item == null || item.WindowHandle == IntPtr.Zero || item.CallbackMessage == 0u)
			{
				return false;
			}
			if (IsWeChat(item))
			{
				// 微信 4.0 对托盘回调消息一律不响应（左键实测也无效），它没有可外部触发的菜单接口；
				// 退一步按左键语义把主界面叫出来，避免右键完全没反应。
				Store.Trace("TRAYACT wechat menu unsupported → activate");
				return ActivateWeChat(item);
			}
			try
			{
				// 托盘程序弹菜单时会自己 SetForegroundWindow + TrackPopupMenu；本进程此刻持有
				// 前台，它的请求会被前台锁定拒掉，菜单一出现就被系统收起（表现为"右键没反应"）。
				// AllowSetForegroundWindow 把前台权限临时授予该进程，菜单才能正常停留。
				AllowSetForegroundWindow(item.ProcessId);
				PostMessage(item.WindowHandle, (int)item.CallbackMessage, new IntPtr((long)(int)item.Id), new IntPtr(0x204L));
				System.Threading.Thread.Sleep(90);
				PostMessage(item.WindowHandle, (int)item.CallbackMessage, new IntPtr((long)(int)item.Id), new IntPtr(0x205L));
				Store.Trace("TRAYACT context menu posted pid=" + item.ProcessId + " uID=" + item.Id);
				return true;
			}
			catch (Exception ex)
			{
				Store.LogError("TrayOverflow.ShowMenu", ex);
				return false;
			}
		}

		// 把同一个程序目录下（HipsMain / GameViewer 之类）刚弹出的窗口切到前台
		private static bool ActivateSameFolder(string exePath)
		{
			if (string.IsNullOrEmpty(exePath))
			{
				return false;
			}
			string folder;
			try
			{
				folder = System.IO.Path.GetDirectoryName(exePath);
			}
			catch
			{
				return false;
			}
			if (string.IsNullOrEmpty(folder))
			{
				return false;
			}
			folder = folder.TrimEnd('\\').ToLowerInvariant();
			IntPtr found = IntPtr.Zero;
			try
			{
				EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
				{
					if (!IsWindowVisible(hWnd))
					{
						return true;
					}
					StringBuilder text = new StringBuilder(512);
					GetWindowText(hWnd, text, 512);
					if (text.Length == 0)
					{
						return true;
					}
					uint owner = 0u;
					GetWindowThreadProcessId(hWnd, out owner);
					if (owner == 0u || (int)owner == System.Diagnostics.Process.GetCurrentProcess().Id)
					{
						return true;
					}
					string path = ProcessPath((int)owner);
					if (path == null)
					{
						return true;
					}
					string dir = System.IO.Path.GetDirectoryName(path);
					if (dir == null || dir.TrimEnd('\\').ToLowerInvariant() != folder)
					{
						return true;
					}
					found = hWnd;
					return false;
				}, IntPtr.Zero);
			}
			catch
			{
				return false;
			}
			if (found == IntPtr.Zero)
			{
				return false;
			}
			try
			{
				ShowWindow(found, 9);
				SetForegroundWindow(found);
				return true;
			}
			catch
			{
				return false;
			}
		}

		private static bool ActivateProcess(int pid)
		{
			if (pid <= 0)
			{
				return false;
			}
			IntPtr titled = IntPtr.Zero;
			IntPtr any = IntPtr.Zero;
			EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
			{
				uint owner = 0u;
				GetWindowThreadProcessId(hWnd, out owner);
				if (owner != (uint)pid)
				{
					return true;
				}
				StringBuilder cls = new StringBuilder(256);
				GetClassName(hWnd, cls, 256);
				string name = cls.ToString();
				if (name.Equals("Shell_TrayWnd", StringComparison.Ordinal) || name.Equals("Progman", StringComparison.Ordinal) || name.Equals("WorkerW", StringComparison.Ordinal) || name.Equals("NotifyIconOverflowWindow", StringComparison.Ordinal) || name.Equals("tooltips_class32", StringComparison.Ordinal))
				{
					return true;
				}
				StringBuilder text = new StringBuilder(512);
				GetWindowText(hWnd, text, 512);
				bool visible = IsWindowVisible(hWnd);
				if (visible && text.Length > 0 && titled == IntPtr.Zero)
				{
					titled = hWnd;
				}
				if (visible && any == IntPtr.Zero)
				{
					any = hWnd;
				}
				return true;
			}, IntPtr.Zero);
			IntPtr target = (titled != IntPtr.Zero) ? titled : any;
			if (target == IntPtr.Zero)
			{
				return false;
			}
			try
			{
				ShowWindow(target, 9);
				SetForegroundWindow(target);
				return true;
			}
			catch
			{
				return false;
			}
		}
		public static IntPtr FindOverflowToolbar()
		{
			IntPtr found = IntPtr.Zero;
			EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
			{
				StringBuilder builder = new StringBuilder(256);
				GetClassName(hWnd, builder, 256);
				if (!builder.ToString().Equals("NotifyIconOverflowWindow", StringComparison.Ordinal))
				{
					return true;
				}
				EnumChildWindows(hWnd, delegate(IntPtr child, IntPtr inner)
				{
					StringBuilder name = new StringBuilder(256);
					GetClassName(child, name, 256);
					if (name.ToString().Equals("ToolbarWindow32", StringComparison.Ordinal))
					{
						found = child;
						return false;
					}
					return true;
				}, IntPtr.Zero);
				return false;
			}, IntPtr.Zero);
			return found;
		}

		private static string ProcessPath(int pid)
		{
			if (pid <= 0)
			{
				return null;
			}
			try
			{
				System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid);
				return process.MainModule.FileName;
			}
			catch
			{
				return null;
			}
		}

		// 转发一次点击给 ^ 面板里的第 index 个图标：先弹开真正的 ^ 面板，再点它。
		public static bool ClickItem(int index)
		{
			try
			{
				IntPtr toolbar = FindOverflowToolbar();
				if (toolbar == IntPtr.Zero)
				{
					return false;
				}
				IntPtr arrow = Native.FindChild(Native.FindChild(Native.FindTopWindow("Shell_TrayWnd"), "TrayNotifyWnd"), "Button");
				if (arrow == IntPtr.Zero)
				{
					return false;
				}
				Native.RECT rect;
				if (!Native.GetWindowRect(arrow, out rect))
				{
					return false;
				}
				Native.ClickAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
				System.Threading.Thread.Sleep(220);
				return ClickToolbarButton(toolbar, index);
			}
			catch (Exception ex)
			{
				Store.Log(ex);
				return false;
			}
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct POINT
		{
			public int X;
			public int Y;
		}

		[DllImport("user32.dll")]
		private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

		[DllImport("user32.dll")]
		private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, ref RECT lParam);

		[StructLayout(LayoutKind.Sequential)]
		private struct RECT
		{
			public int Left;
			public int Top;
			public int Right;
			public int Bottom;
		}

		// 用工具栏自己的按钮矩形拿到屏幕坐标后点击（不依赖固定间距）
		private static bool ClickToolbarButton(IntPtr toolbar, int index)
		{
			RECT rect = default(RECT);
			SendMessage(toolbar, 0x41D, index, ref rect);
			POINT point = new POINT();
			point.X = (rect.Left + rect.Right) / 2;
			point.Y = (rect.Top + rect.Bottom) / 2;
			ClientToScreen(toolbar, ref point);
			Native.ClickAt(point.X, point.Y);
			return true;
		}
	}
}
