using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KerbalVR
{
	/// <summary>
	/// Takes the native VR libraries (and two managed ones) from GameData/KerbalVR/PluginData, so no installer has to
	/// copy them into the game's own folders.  Tested 2026-12: Unity does NOT use an XRSDKOpenVR.dll that was only
	/// preloaded from PluginData, so the native ones are copied into KSP_x64_Data/Plugins on first run; preloading
	/// is only the fallback when that copy fails.  Once a library is loaded in the process, later requests for it by
	/// name (the SteamVR plugin's DllImport("openvr_api"), Unity loading its OpenVR device) get the loaded copy.
	/// This must run before the OpenVR device is loaded, i.e. before VR is started for the first time.
	/// If the files are not in PluginData nothing happens and the copies in KSP_x64_Data/Plugins are used as before.
	/// </summary>
	static class NativeLoader
	{
		[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern IntPtr LoadLibrary(string lpFileName);

		[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern bool SetDllDirectory(string lpPathName);

		[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern IntPtr GetModuleHandle(string lpModuleName);

		// order matters: XRSDKOpenVR.dll depends on openvr_api.dll
		static readonly string[] libraries = { "openvr_api.dll", "XRSDKOpenVR.dll" };

		// managed libraries the SteamVR plugin needs that KSP does not ship; the installer used to copy them to KSP_x64_Data/Managed
		static readonly string[] managedLibraries = { "System.Runtime.Serialization", "System.ServiceModel.Internals" };

		static bool done;

		public static string PluginDataPath
		{
			get
			{
				string pluginsPath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
				return Path.GetFullPath(Path.Combine(pluginsPath, "..", "PluginData"));
			}
		}

		static Assembly ResolveManaged(object sender, ResolveEventArgs args)
		{
			try
			{
				string name = new AssemblyName(args.Name).Name;
				if (Array.IndexOf(managedLibraries, name) < 0) return null;
				string path = Path.Combine(PluginDataPath, name + ".dll");
				if (!File.Exists(path)) return null;
				Utils.Log("NativeLoader: loading " + path);
				return Assembly.LoadFrom(path);
			}
			catch (Exception e)
			{
				Utils.LogError("NativeLoader: " + e);
				return null;
			}
		}

		/// <summary>
		/// Makes sure the native libraries are in KSP_x64_Data/Plugins.  Returns true if they all are.
		/// </summary>
		static bool CopyToGamePlugins(string pluginDataPath)
		{
			try
			{
				string gamePluginsPath = Path.Combine(Path.GetFullPath(UnityEngine.Application.dataPath), "Plugins");
				foreach (string library in libraries)
				{
					string target = Path.Combine(gamePluginsPath, library);
					if (File.Exists(target)) continue;
					string source = Path.Combine(pluginDataPath, library);
					if (!File.Exists(source))
					{
						Utils.LogWarning("NativeLoader: missing " + source);
						return false;
					}
					Directory.CreateDirectory(gamePluginsPath);
					File.Copy(source, target, false);
					Utils.Log("NativeLoader: copied " + library + " to " + gamePluginsPath);
				}
				Utils.Log("NativeLoader: native VR libraries are in " + gamePluginsPath);
				return true;
			}
			catch (Exception e)
			{
				Utils.LogError("NativeLoader: could not copy the native VR libraries into the game's Plugins folder: " + e.Message);
				return false;
			}
		}

		public static void Load()
		{
			if (done) return;
			done = true;

			try
			{
				// only asked when the runtime can't find these in KSP_x64_Data/Managed
				AppDomain.CurrentDomain.AssemblyResolve += ResolveManaged;

				if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;

				string pluginDataPath = PluginDataPath;

				if (!File.Exists(Path.Combine(pluginDataPath, libraries[0])))
				{
					Utils.Log("NativeLoader: no native libraries in " + pluginDataPath + "; using the ones in KSP_x64_Data/Plugins");
					return;
				}

				// Unity only looks for its OpenVR device plugin in KSP_x64_Data/Plugins (a copy loaded from elsewhere is
				// ignored and the device silently fails to load), so put the files there if they are missing.  The device
				// is not loaded until VR is first started, so no restart is needed.
				if (CopyToGamePlugins(pluginDataPath))
				{
					return;
				}

				// could not copy: at least openvr_api can be used from here
				// lets anything that asks for these libraries by name later find them here too
				SetDllDirectory(pluginDataPath);

				foreach (string library in libraries)
				{
					string name = Path.GetFileNameWithoutExtension(library);
					if (GetModuleHandle(name) != IntPtr.Zero)
					{
						Utils.Log("NativeLoader: " + library + " was already loaded (from KSP_x64_Data/Plugins)");
						continue;
					}

					string path = Path.Combine(pluginDataPath, library);
					if (!File.Exists(path))
					{
						Utils.LogWarning("NativeLoader: missing " + path);
						continue;
					}

					IntPtr handle = LoadLibrary(path);
					if (handle == IntPtr.Zero)
					{
						Utils.LogError("NativeLoader: could not load " + path + " (error " + Marshal.GetLastWin32Error() + ")");
					}
					else
					{
						Utils.Log("NativeLoader: loaded " + path);
					}
				}
			}
			catch (Exception e)
			{
				Utils.LogError("NativeLoader: " + e);
			}
		}
	}
}
