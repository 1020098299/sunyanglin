using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace GlassBoard;

// 任务栏固定项（"固定到任务栏"的快捷方式）：与任务栏上「没运行也会显示」的图标对齐。
// 数据来源：资源管理器维护的 User Pinned\TaskBar 目录（每个固定项一个 .lnk）。
// 只读不改；点击时直接用 Shell 打开该 .lnk，行为与点任务栏一致（未运行则启动，已运行则切回）。
public static class TaskbarPinned
{
	public sealed class Item
	{
		public string Path;
		public string Name;
	}

	private static List<Item> cache;
	private static int cacheTick = int.MinValue;
	private static readonly Regex DupSuffix = new Regex("\\s*\\(\\d+\\)$", RegexOptions.Compiled);

	public static List<Item> List()
	{
		int tick = Environment.TickCount;
		if (cache != null && tick - cacheTick >= 0 && tick - cacheTick < 3000)
		{
			return cache;
		}
		List<Item> list = new List<Item>();
		try
		{
			string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar");
			if (Directory.Exists(dir))
			{
				foreach (string file in Directory.GetFiles(dir, "*.lnk"))
				{
					string name = DupSuffix.Replace(Path.GetFileNameWithoutExtension(file), "").Trim();
					if (string.IsNullOrWhiteSpace(name))
					{
						continue;
					}
					bool duplicate = false;
					foreach (Item existing in list)
					{
						if (existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
						{
							duplicate = true;
							break;
						}
					}
					if (!duplicate)
					{
						list.Add(new Item
						{
							Path = file,
							Name = name
						});
					}
				}
			}
		}
		catch
		{
		}
		cache = list;
		cacheTick = tick;
		return list;
	}
}
