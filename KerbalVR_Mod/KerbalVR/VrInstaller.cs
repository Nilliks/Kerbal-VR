using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// Replaces vrinstaller.exe.  When Unity's VR support is not enabled in the game files, asks the player once and
	/// then makes the change itself: the patched globalgamemanagers is prepared while the game runs, and a small
	/// script swaps it in after KSP has closed (the game keeps the file open) and starts KSP again.
	///
	/// The device list written is ["None", "OpenVR"]: the game always boots flat with VR off and SteamVR is only
	/// started when the player toggles VR mode on.
	///
	/// The untouched original is kept next to the file as globalgamemanagers.KerbalVR-original.
	/// If Steam restores the file (verify, reinstall), the prompt simply comes back.
	/// </summary>
	static class VrInstaller
	{
		static readonly string[] devices = { "None", "OpenVR" };

		const string DialogName = "KerbalVREnableVR";
		const string BackupSuffix = ".KerbalVR-original";

		static string GameFilePath { get { return Path.Combine(Path.GetFullPath(Application.dataPath), "globalgamemanagers"); } }
		static string PatchedFilePath { get { return Path.Combine(NativeLoader.PluginDataPath, "globalgamemanagers.patched"); } }
		static string ScriptPath { get { return Path.Combine(NativeLoader.PluginDataPath, "apply_vr_patch.cmd"); } }
		static string ResultPath { get { return Path.Combine(NativeLoader.PluginDataPath, "vr_patch_result.txt"); } }
		static string DeclinedPath { get { return Path.Combine(NativeLoader.PluginDataPath, "vr_patch_declined.txt"); } }

		static bool dialogOpen;

		/// <summary>
		/// Called at startup when VR is already enabled in the game files: removes what an earlier patch run left behind.
		/// </summary>
		public static void CleanUp()
		{
			try
			{
				if (File.Exists(ResultPath)) Utils.Log("VrInstaller: VR is enabled in the game files (last patch result: " + File.ReadAllText(ResultPath).Trim() + ")");
				foreach (string path in new[] { PatchedFilePath, ScriptPath, ResultPath, DeclinedPath })
				{
					if (File.Exists(path)) File.Delete(path);
				}
			}
			catch (Exception e)
			{
				Utils.LogWarning("VrInstaller: cleanup failed: " + e.Message);
			}
		}

		/// <summary>
		/// Called at startup when VR is not enabled in the game files.
		/// </summary>
		public static void OfferAtStartup()
		{
			if (File.Exists(DeclinedPath))
			{
				Utils.Log("VrInstaller: VR is not enabled in the game files and the player asked not to be prompted.  Toggling VR mode shows the prompt again.");
				return;
			}
			ShowPrompt();
		}

		/// <summary>
		/// Shows the "enable VR" prompt.  Also called when the player toggles VR mode while VR is not enabled.
		/// </summary>
		public static void ShowPrompt()
		{
			if (dialogOpen) return;

			if (Application.platform != RuntimePlatform.WindowsPlayer)
			{
				Utils.LogWarning("VrInstaller: VR is not enabled in the game files, and the automatic patch only supports Windows.");
				return;
			}

			string lastResult = null;
			try { if (File.Exists(ResultPath)) lastResult = File.ReadAllText(ResultPath).Trim(); } catch { }

			string error = null;
			try
			{
				PreparePatchedFile();
			}
			catch (Exception e)
			{
				error = e.Message;
				Utils.LogError("VrInstaller: could not prepare the patched game file: " + e);
			}

			string message;
			var buttons = new List<DialogGUIBase>();

			if (error != null)
			{
				message = "Kerbal VR could not prepare the change that enables VR in the game files:\n\n" + error +
					"\n\nThe game works normally without VR.  Please report this with your KSP.log.";
				buttons.Add(new DialogGUIButton("Close", CloseDialog));
			}
			else
			{
				message = "Kerbal VR needs a one-time change to one of the game's files to make VR available.\n\n" +
					"The game will close, the change is made, and the game starts again.  " +
					"The game will still start on the monitor with VR off; VR only starts when you toggle VR mode.\n\n" +
					"File: " + GameFilePath + "\nA copy of the original is kept as globalgamemanagers" + BackupSuffix + ".";
				if (lastResult != null && lastResult != "ok")
				{
					message += "\n\n<color=orange>The last attempt did not work (" + lastResult + ").  If it keeps failing, close the game and copy\n" +
						PatchedFilePath + "\nover the file above yourself.</color>";
				}
				buttons.Add(new DialogGUIButton("Enable VR and restart", Apply));
				buttons.Add(new DialogGUIButton("Not now", CloseDialog));
				buttons.Add(new DialogGUIButton("Don't ask again", Decline));
			}

			var dialog = new MultiOptionDialog(DialogName, message, "Kerbal VR", HighLogic.UISkin, 450f, buttons.ToArray());
			PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dialog, true, HighLogic.UISkin);
			dialogOpen = true;
		}

		static void CloseDialog()
		{
			dialogOpen = false;
		}

		static void Decline()
		{
			dialogOpen = false;
			try
			{
				File.WriteAllText(DeclinedPath, "Delete this file to be asked again about enabling VR at startup.");
			}
			catch (Exception e)
			{
				Utils.LogWarning("VrInstaller: " + e.Message);
			}
		}

		static byte[] ReadGameFile()
		{
			// the game has this file open, so share everything
			using (var stream = new FileStream(GameFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
			{
				var data = new byte[stream.Length];
				int read = 0;
				while (read < data.Length)
				{
					int n = stream.Read(data, read, data.Length - read);
					if (n <= 0) throw new IOException("could not read " + GameFilePath);
					read += n;
				}
				return data;
			}
		}

		static void PreparePatchedFile()
		{
			byte[] original = ReadGameFile();
			List<string> current = GlobalGameManagersPatcher.GetDevices(original);
			Utils.Log("VrInstaller: enabledVRDevices in the game file: [" + string.Join(", ", current.ToArray()) + "]");
			if (current.Contains("OpenVR"))
			{
				throw new InvalidOperationException("The game file already lists OpenVR, but Unity does not offer it.  Restart KSP; if this message comes back, verify the game files in Steam.");
			}

			// Patch() re-reads its result and throws unless only the device list changed
			byte[] patched = GlobalGameManagersPatcher.Patch(original, devices);
			Directory.CreateDirectory(NativeLoader.PluginDataPath);
			File.WriteAllBytes(PatchedFilePath, patched);
		}

		static string Quote(string argument)
		{
			return "\"" + argument.Replace("\"", "\\\"") + "\"";
		}

		static void Apply()
		{
			dialogOpen = false;
			try
			{
				Process game = Process.GetCurrentProcess();
				string exePath = game.MainModule.FileName;
				string exeName = Path.GetFileName(exePath);

				var arguments = new StringBuilder();
				string[] commandLine = Environment.GetCommandLineArgs();
				for (int i = 1; i < commandLine.Length; i++)
				{
					arguments.Append(' ').Append(Quote(commandLine[i]));
				}

				// Waits (up to 2 minutes) for this KSP process to end, keeps the original, swaps in the patched file,
				// records the result and starts KSP again with the same arguments.
				string script = string.Join("\r\n", new[]
				{
					"@echo off",
					"chcp 65001 >nul",
					"set /a tries=0",
					":wait",
					"tasklist /FI \"PID eq " + game.Id + "\" /FI \"IMAGENAME eq " + exeName + "\" /NH 2>nul | find /I \"" + exeName + "\" >nul",
					"if errorlevel 1 goto closed",
					"set /a tries+=1",
					"if %tries% GEQ 120 goto failed",
					"ping -n 2 127.0.0.1 >nul",
					"goto wait",
					":closed",
					"if exist \"" + GameFilePath + BackupSuffix + "\" goto swap",
					"copy /y /b \"" + GameFilePath + "\" \"" + GameFilePath + BackupSuffix + "\" >nul",
					"if errorlevel 1 goto failed",
					":swap",
					"copy /y /b \"" + PatchedFilePath + "\" \"" + GameFilePath + "\" >nul",
					"if errorlevel 1 goto failed",
					"echo ok> \"" + ResultPath + "\"",
					"goto relaunch",
					":failed",
					"echo could not write the game file> \"" + ResultPath + "\"",
					":relaunch",
					"start \"\" /D \"" + Path.GetDirectoryName(exePath) + "\" \"" + exePath + "\"" + arguments,
					"",
				});
				File.WriteAllText(ScriptPath, script, new UTF8Encoding(false));
				File.WriteAllText(ResultPath, "the helper script did not finish");

				var startInfo = new ProcessStartInfo("cmd.exe", "/c \"" + Quote(ScriptPath) + "\"");
				startInfo.UseShellExecute = false;
				startInfo.CreateNoWindow = true;
				startInfo.WorkingDirectory = NativeLoader.PluginDataPath;
				Process.Start(startInfo);

				Utils.Log("VrInstaller: helper started, closing the game to patch " + GameFilePath);
				Application.Quit();
			}
			catch (Exception e)
			{
				Utils.LogError("VrInstaller: could not start the patch: " + e);
				ScreenMessages.PostScreenMessage("[KerbalVR] Could not start the patch: " + e.Message, 15.0f, ScreenMessageStyle.UPPER_CENTER);
			}
		}
	}
}
