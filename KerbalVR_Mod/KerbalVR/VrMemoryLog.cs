using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;

namespace KerbalVR
{
	/// <summary>
	/// Writes what is using memory to the log just before VR starts and at a few moments afterwards, with what
	/// changed in between, so that the cost of switching VR on can be read from KSP.log instead of guessed.
	/// </summary>
	static class VrMemoryLog
	{
		static readonly float[] SnapshotDelays = { 3.0f, 10.0f, 25.0f, 60.0f };

		class Snapshot
		{
			public long workingSet, privateBytes, unityAllocated, unityReserved, monoUsed, monoHeap, graphicsDriver;
			public long systemFreeRam, systemTotalRam, systemCommitFree, systemCommitLimit;
			public long renderTextureBytes, textureBytes;
			public int renderTextureCount, textureCount;
			// name + size -> (count, bytes)
			public Dictionary<string, KeyValuePair<int, long>> renderTextures = new Dictionary<string, KeyValuePair<int, long>>();
			public Dictionary<string, KeyValuePair<int, long>> textures = new Dictionary<string, KeyValuePair<int, long>>();
		}

		// Mono's Process.PrivateMemorySize64 returns the working set on this runtime, so ask Windows directly
		[StructLayout(LayoutKind.Sequential)]
		struct PROCESS_MEMORY_COUNTERS_EX
		{
			public uint cb;
			public uint PageFaultCount;
			public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
		}

		[StructLayout(LayoutKind.Sequential)]
		struct MEMORYSTATUSEX
		{
			public uint dwLength;
			public uint dwMemoryLoad;
			public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
		}

		[DllImport("kernel32.dll")]
		static extern IntPtr GetCurrentProcess();

		[DllImport("psapi.dll", SetLastError = true)]
		static extern bool GetProcessMemoryInfo(IntPtr process, out PROCESS_MEMORY_COUNTERS_EX counters, uint size);

		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

		static void ReadWindowsMemory(Snapshot snapshot)
		{
			try
			{
				if (GetProcessMemoryInfo(GetCurrentProcess(), out PROCESS_MEMORY_COUNTERS_EX counters, (uint)Marshal.SizeOf(typeof(PROCESS_MEMORY_COUNTERS_EX))))
				{
					snapshot.workingSet = (long)counters.WorkingSetSize.ToUInt64();
					snapshot.privateBytes = (long)counters.PrivateUsage.ToUInt64();
				}

				var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
				if (GlobalMemoryStatusEx(ref status))
				{
					snapshot.systemFreeRam = (long)status.ullAvailPhys;
					snapshot.systemTotalRam = (long)status.ullTotalPhys;
					snapshot.systemCommitFree = (long)status.ullAvailPageFile;
					snapshot.systemCommitLimit = (long)status.ullTotalPageFile;
				}
			}
			catch (Exception)
			{
				// not Windows, or the call is unavailable: the figures stay at zero
			}
		}

		static Snapshot baseline;
		static float startedAt = -1;
		static int nextSnapshot;

		/// <summary>Call just before VR is switched on.</summary>
		// Counting every texture in the game takes long enough to be felt as a hitch, so this is only for diagnosis.
		public static bool vrLogMemory = false;

		public static void Begin()
		{
			if (!vrLogMemory) return;
			// one series per VR start
			if (startedAt >= 0 && Time.realtimeSinceStartup - startedAt < 20.0f) return;

			try
			{
				baseline = Take();
				startedAt = Time.realtimeSinceStartup;
				nextSnapshot = 0;
				Report("before VR", baseline, null);
			}
			catch (Exception e)
			{
				Utils.LogError("VR memory log failed: " + e);
				startedAt = -1;
			}
		}

		/// <summary>Called once per frame.</summary>
		public static void Update()
		{
			if (startedAt < 0 || baseline == null) return;
			if (nextSnapshot >= SnapshotDelays.Length) { startedAt = -1; return; }
			if (Time.realtimeSinceStartup - startedAt < SnapshotDelays[nextSnapshot]) return;

			float delay = SnapshotDelays[nextSnapshot++];
			try
			{
				Report($"{delay:0} s after VR start", Take(), baseline);
			}
			catch (Exception e)
			{
				Utils.LogError("VR memory log failed: " + e);
				startedAt = -1;
			}
		}

		static Snapshot Take()
		{
			var snapshot = new Snapshot();

			ReadWindowsMemory(snapshot);
			snapshot.unityAllocated = Profiler.GetTotalAllocatedMemoryLong();
			snapshot.unityReserved = Profiler.GetTotalReservedMemoryLong();
			snapshot.monoUsed = Profiler.GetMonoUsedSizeLong();
			snapshot.monoHeap = Profiler.GetMonoHeapSizeLong();
			snapshot.graphicsDriver = Profiler.GetAllocatedMemoryForGraphicsDriver();

			foreach (RenderTexture texture in Resources.FindObjectsOfTypeAll<RenderTexture>())
			{
				long bytes = texture.IsCreated() ? SizeOf(texture) : 0;
				snapshot.renderTextureBytes += bytes;
				snapshot.renderTextureCount++;
				Add(snapshot.renderTextures, $"{texture.name} {texture.width}x{texture.height}{(texture.volumeDepth > 1 ? "x" + texture.volumeDepth : "")} {texture.format} aa{texture.antiAliasing}", bytes);
			}

			foreach (Texture texture in Resources.FindObjectsOfTypeAll<Texture>())
			{
				if (texture is RenderTexture) continue;
				long bytes = Profiler.GetRuntimeMemorySizeLong(texture);
				snapshot.textureBytes += bytes;
				snapshot.textureCount++;
				Add(snapshot.textures, $"{texture.name} {texture.width}x{texture.height} {texture.GetType().Name}", bytes);
			}

			return snapshot;
		}

		static long SizeOf(RenderTexture texture)
		{
			long bytes = Profiler.GetRuntimeMemorySizeLong(texture);
			if (bytes > 0) return bytes;

			// rough estimate when the profiler has no number
			long pixels = (long)texture.width * texture.height * Mathf.Max(1, texture.volumeDepth) * Mathf.Max(1, texture.antiAliasing);
			return pixels * 8;
		}

		static void Add(Dictionary<string, KeyValuePair<int, long>> map, string key, long bytes)
		{
			map.TryGetValue(key, out KeyValuePair<int, long> existing);
			map[key] = new KeyValuePair<int, long>(existing.Key + 1, existing.Value + bytes);
		}

		static string MB(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0");

		static string Delta(long now, long before) => $"{MB(now)} MB ({(now >= before ? "+" : "")}{MB(now - before)})";

		static void Report(string label, Snapshot now, Snapshot before)
		{
			var text = new StringBuilder();
			text.AppendLine($"VR memory, {label}:");
			if (before == null)
			{
				text.AppendLine($"  game: in RAM {MB(now.workingSet)} MB, committed {MB(now.privateBytes)} MB");
				text.AppendLine($"  whole PC: free RAM {MB(now.systemFreeRam)} of {MB(now.systemTotalRam)} MB, commit free {MB(now.systemCommitFree)} of {MB(now.systemCommitLimit)} MB");
				text.AppendLine($"  Unity allocated {MB(now.unityAllocated)} MB, reserved {MB(now.unityReserved)} MB, graphics driver {MB(now.graphicsDriver)} MB, Mono {MB(now.monoUsed)} of {MB(now.monoHeap)} MB");
				text.AppendLine($"  render textures: {now.renderTextureCount}, {MB(now.renderTextureBytes)} MB; other textures: {now.textureCount}, {MB(now.textureBytes)} MB");
				AppendLargest(text, "largest render textures", now.renderTextures, 15);
			}
			else
			{
				text.AppendLine($"  game: in RAM {Delta(now.workingSet, before.workingSet)}, committed {Delta(now.privateBytes, before.privateBytes)}");
				text.AppendLine($"  whole PC: free RAM {Delta(now.systemFreeRam, before.systemFreeRam)} of {MB(now.systemTotalRam)} MB, commit free {Delta(now.systemCommitFree, before.systemCommitFree)} of {MB(now.systemCommitLimit)} MB");
				text.AppendLine($"  Unity allocated {Delta(now.unityAllocated, before.unityAllocated)}, reserved {Delta(now.unityReserved, before.unityReserved)}, graphics driver {Delta(now.graphicsDriver, before.graphicsDriver)}, Mono used {Delta(now.monoUsed, before.monoUsed)}, Mono heap {Delta(now.monoHeap, before.monoHeap)}");
				text.AppendLine($"  render textures: {now.renderTextureCount} ({now.renderTextureCount - before.renderTextureCount:+0;-0;0}), {Delta(now.renderTextureBytes, before.renderTextureBytes)}; other textures: {now.textureCount} ({now.textureCount - before.textureCount:+0;-0;0}), {Delta(now.textureBytes, before.textureBytes)}");
				AppendChanges(text, "render textures that grew or are new", now.renderTextures, before.renderTextures, 25);
				AppendChanges(text, "other textures that grew or are new", now.textures, before.textures, 15);
				AppendLargest(text, "largest render textures now", now.renderTextures, 15);
			}

			Utils.Log(text.ToString());
		}

		static void AppendLargest(StringBuilder text, string title, Dictionary<string, KeyValuePair<int, long>> map, int count)
		{
			text.AppendLine($"  {title}:");
			foreach (var pair in map.OrderByDescending(p => p.Value.Value).Take(count))
			{
				text.AppendLine($"    {MB(pair.Value.Value)} MB  x{pair.Value.Key}  {pair.Key}");
			}
		}

		static void AppendChanges(StringBuilder text, string title, Dictionary<string, KeyValuePair<int, long>> now, Dictionary<string, KeyValuePair<int, long>> before, int count)
		{
			var changes = new List<KeyValuePair<string, long>>();
			foreach (var pair in now)
			{
				before.TryGetValue(pair.Key, out KeyValuePair<int, long> old);
				long difference = pair.Value.Value - old.Value;
				if (difference > 1024 * 1024) changes.Add(new KeyValuePair<string, long>($"x{pair.Value.Key} (was x{old.Key})  {pair.Key}", difference));
			}

			text.AppendLine($"  {title}: {changes.Count}, {MB(changes.Sum(c => c.Value))} MB in total");
			foreach (var change in changes.OrderByDescending(c => c.Value).Take(count))
			{
				text.AppendLine($"    +{MB(change.Value)} MB  {change.Key}");
			}
		}
	}
}
