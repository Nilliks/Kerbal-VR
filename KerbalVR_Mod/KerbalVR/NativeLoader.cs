using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KerbalVR
{
	/// <summary>
	/// Loads the native VR libraries from GameData/KerbalVR/PluginData, so they don't have to be copied into
	/// KSP_x64_Data/Plugins by an installer.  Once a library is loaded in the process, later requests for it by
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

		static bool done;

		public static void Load()
		{
			if (done) return;
			done = true;

			try
			{
				if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;

				string pluginsPath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
				string pluginDataPath = Path.GetFullPath(Path.Combine(pluginsPath, "..", "PluginData"));

				if (!File.Exists(Path.Combine(pluginDataPath, libraries[0])))
				{
					Utils.Log("NativeLoader: no native libraries in " + pluginDataPath + "; using the ones in KSP_x64_Data/Plugins");
					return;
				}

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
