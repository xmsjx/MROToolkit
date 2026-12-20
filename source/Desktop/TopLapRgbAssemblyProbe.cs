using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;

namespace MROToolkit.Desktop;

/// <summary>
/// TopLapRGB 相关程序集暂放在程序目录的 TopLapRgb 子目录：默认探测找不到时按文件名从该目录加载。
/// 开发构建或旧版布局把这些文件放在程序目录根下时仍由默认探测命中，两种布局都能用。
/// </summary>
internal static class TopLapRgbAssemblyProbe
{
	internal const string FolderName = "TopLapRgb";

	private static int _registered;

	[ModuleInitializer]
	internal static void Register()
	{
		if (Interlocked.Exchange(ref _registered, 1) != 0)
		{
			return;
		}
		AssemblyLoadContext.Default.Resolving += Resolve;
	}

	private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
	{
		string? path = Find(name.Name);
		if (path == null)
		{
			return null;
		}
		try
		{
			return context.LoadFromAssemblyPath(path);
		}
		catch (Exception ex)
		{
			Logger.WriteError("[toplaprgb] 从 " + FolderName + " 目录加载 " + name.Name + " 失败：" + ex.GetType().Name + " " + ex.Message);
			return null;
		}
	}

	/// <summary>返回 TopLapRgb 目录下同名程序集的完整路径；文件名不合法或文件不存在时返回 null。</summary>
	internal static string? Find(string? simpleName)
	{
		if (string.IsNullOrWhiteSpace(simpleName)
			|| !string.Equals(Path.GetFileName(simpleName), simpleName, StringComparison.Ordinal))
		{
			return null;
		}
		string candidate = Path.Combine(AppContext.BaseDirectory, FolderName, simpleName + ".dll");
		return File.Exists(candidate) ? candidate : null;
	}
}
