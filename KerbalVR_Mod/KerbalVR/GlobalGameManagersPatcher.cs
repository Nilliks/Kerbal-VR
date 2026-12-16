using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KerbalVR
{
	/// <summary>
	/// Reads and rewrites the enabledVRDevices list of the BuildSettings object in KSP_x64_Data/globalgamemanagers.
	/// This is what vrinstaller.exe used to do.  Unity reads the list when the game boots; a device can only be
	/// loaded later with XRSettings.LoadDeviceByName if it is in it.
	///
	/// Only handles what KSP 1.12.x ships: serialized file format 21 (Unity 2019.4), little endian, no type trees.
	/// Anything unexpected throws and nothing is written.
	///
	/// This file has no Unity or KSP dependencies so it can be compiled and tested on its own.
	/// </summary>
	public static class GlobalGameManagersPatcher
	{
		const int BuildSettingsClassId = 141;
		const int MonoBehaviourClassId = 114;
		const int SupportedFormat = 21;
		const int Align = 8; // object alignment in the data section

		class ObjectInfo
		{
			public int entry; // offset of the entry in the object table
			public long pathId;
			public uint start;
			public uint size;
			public int typeIndex;
			public int classId;
		}

		class SerializedFile
		{
			public byte[] data;
			public uint metadataSize, fileSize, format, dataOffset;
			public List<ObjectInfo> objects = new List<ObjectInfo>();
			public int afterObjectTable;

			public SerializedFile(byte[] data)
			{
				this.data = data;
				if (data.Length < 64) throw new InvalidDataException("file is too small");
				metadataSize = ReadUInt32BE(data, 0);
				fileSize = ReadUInt32BE(data, 4);
				format = ReadUInt32BE(data, 8);
				dataOffset = ReadUInt32BE(data, 12);
				if (format != SupportedFormat) throw new InvalidDataException("unsupported serialized file format " + format);
				if (data[16] != 0) throw new InvalidDataException("big endian files are not supported");
				if (fileSize != data.Length) throw new InvalidDataException("header says " + fileSize + " bytes but the file has " + data.Length);

				int pos = 20;
				while (data[pos] != 0) pos++; // unity version string
				pos++;
				pos += 4; // platform
				bool typeTree = data[pos] != 0;
				pos += 1;
				if (typeTree) throw new InvalidDataException("files with type trees are not supported");

				int typeCount = BitConverter.ToInt32(data, pos);
				pos += 4;
				if (typeCount < 0 || typeCount > 100000) throw new InvalidDataException("implausible type count");
				var classIds = new List<int>();
				for (int i = 0; i < typeCount; i++)
				{
					int classId = BitConverter.ToInt32(data, pos);
					pos += 4 + 1 + 2; // class id, isStripped, scriptTypeIndex
					if (classId == MonoBehaviourClassId) pos += 16; // script id
					pos += 16; // old type hash
					classIds.Add(classId);
				}

				int objectCount = BitConverter.ToInt32(data, pos);
				pos += 4;
				if (objectCount < 0 || objectCount > 1000000) throw new InvalidDataException("implausible object count");
				for (int i = 0; i < objectCount; i++)
				{
					pos = (pos + 3) & ~3;
					var o = new ObjectInfo();
					o.entry = pos;
					o.pathId = BitConverter.ToInt64(data, pos);
					o.start = BitConverter.ToUInt32(data, pos + 8);
					o.size = BitConverter.ToUInt32(data, pos + 12);
					o.typeIndex = BitConverter.ToInt32(data, pos + 16);
					if (o.typeIndex < 0 || o.typeIndex >= classIds.Count) throw new InvalidDataException("bad type index");
					o.classId = classIds[o.typeIndex];
					objects.Add(o);
					pos += 20;
				}
				afterObjectTable = pos;
				if (pos > 20 + metadataSize) throw new InvalidDataException("object table runs past the metadata block");
				foreach (var o in objects)
				{
					if ((long)dataOffset + o.start + o.size > data.Length) throw new InvalidDataException("object " + o.pathId + " runs past the end of the file");
				}
			}

			public byte[] ObjectBytes(ObjectInfo o)
			{
				var result = new byte[o.size];
				Buffer.BlockCopy(data, (int)(dataOffset + o.start), result, 0, (int)o.size);
				return result;
			}

			public ObjectInfo BuildSettings()
			{
				ObjectInfo found = null;
				foreach (var o in objects)
				{
					if (o.classId != BuildSettingsClassId) continue;
					if (found != null) throw new InvalidDataException("more than one BuildSettings object");
					found = o;
				}
				if (found == null) throw new InvalidDataException("no BuildSettings object");
				return found;
			}
		}

		static uint ReadUInt32BE(byte[] data, int pos)
		{
			return ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) | ((uint)data[pos + 2] << 8) | data[pos + 3];
		}

		static void WriteUInt32BE(byte[] data, int pos, uint value)
		{
			data[pos] = (byte)(value >> 24);
			data[pos + 1] = (byte)(value >> 16);
			data[pos + 2] = (byte)(value >> 8);
			data[pos + 3] = (byte)value;
		}

		static List<string> ReadStringVector(byte[] buf, ref int pos)
		{
			if (pos + 4 > buf.Length) throw new InvalidDataException("BuildSettings layout not recognised");
			int count = BitConverter.ToInt32(buf, pos);
			pos += 4;
			if (count < 0 || count >= 10000) throw new InvalidDataException("implausible string count; BuildSettings layout not recognised");
			var result = new List<string>();
			for (int i = 0; i < count; i++)
			{
				if (pos + 4 > buf.Length) throw new InvalidDataException("BuildSettings layout not recognised");
				int n = BitConverter.ToInt32(buf, pos);
				pos += 4;
				if (n < 0 || n > buf.Length - pos) throw new InvalidDataException("implausible string length; BuildSettings layout not recognised");
				result.Add(Encoding.UTF8.GetString(buf, pos, n));
				pos = (pos + n + 3) & ~3;
			}
			return result;
		}

		static byte[] WriteStringVector(IList<string> strings)
		{
			var stream = new MemoryStream();
			stream.Write(BitConverter.GetBytes(strings.Count), 0, 4);
			foreach (string s in strings)
			{
				byte[] b = Encoding.UTF8.GetBytes(s);
				stream.Write(BitConverter.GetBytes(b.Length), 0, 4);
				stream.Write(b, 0, b.Length);
				int padding = (4 - b.Length % 4) % 4;
				stream.Write(new byte[4], 0, padding);
			}
			return stream.ToArray();
		}

		/// <summary>
		/// BuildSettings starts with: scenes, preloadedPlugins, enabledVRDevices (all string vectors).
		/// </summary>
		static List<string> LocateVrDevices(byte[] obj, out int start, out int end)
		{
			int pos = 0;
			List<string> scenes = ReadStringVector(obj, ref pos);
			if (scenes.Count == 0) throw new InvalidDataException("BuildSettings does not start with a scene list; layout not recognised");
			foreach (string scene in scenes)
			{
				if (!scene.EndsWith(".unity")) throw new InvalidDataException("BuildSettings does not start with a scene list; layout not recognised");
			}
			ReadStringVector(obj, ref pos); // preloaded plugins
			start = pos;
			List<string> devices = ReadStringVector(obj, ref pos);
			end = pos;
			return devices;
		}

		/// <summary>
		/// Returns the enabledVRDevices list of a globalgamemanagers file.
		/// </summary>
		public static List<string> GetDevices(byte[] data)
		{
			var f = new SerializedFile(data);
			int a, b;
			return LocateVrDevices(f.ObjectBytes(f.BuildSettings()), out a, out b);
		}

		/// <summary>
		/// Returns a copy of the file with the enabledVRDevices list replaced.  The result is re-read and checked:
		/// only the device list may differ from the original.
		/// </summary>
		public static byte[] Patch(byte[] data, IList<string> devices)
		{
			var f = new SerializedFile(data);
			ObjectInfo target = f.BuildSettings();
			byte[] oldObj = f.ObjectBytes(target);
			int a, b;
			LocateVrDevices(oldObj, out a, out b);

			byte[] vector = WriteStringVector(devices);
			byte[] newObj = new byte[a + vector.Length + (oldObj.Length - b)];
			Buffer.BlockCopy(oldObj, 0, newObj, 0, a);
			Buffer.BlockCopy(vector, 0, newObj, a, vector.Length);
			Buffer.BlockCopy(oldObj, b, newObj, a + vector.Length, oldObj.Length - b);

			int oldStart = (int)(f.dataOffset + target.start);
			int oldEnd = oldStart + (int)target.size;

			// the space the object occupied up to the next object (or the end of the file), i.e. including padding
			bool hasLater = false;
			uint nextStart = uint.MaxValue;
			foreach (var o in f.objects)
			{
				if (o.start > target.start)
				{
					hasLater = true;
					if (o.start < nextStart) nextStart = o.start;
				}
			}
			int oldSlotEnd = hasLater ? (int)(f.dataOffset + nextStart) : data.Length;
			for (int i = oldEnd; i < oldSlotEnd; i++)
			{
				if (data[i] != 0) throw new InvalidDataException("unexpected non-zero bytes after BuildSettings");
			}
			int newSlot = hasLater ? newObj.Length + (Align - newObj.Length % Align) % Align : newObj.Length;
			int delta = newSlot - (oldSlotEnd - oldStart);

			byte[] result = new byte[data.Length + delta];
			Buffer.BlockCopy(data, 0, result, 0, oldStart);
			Buffer.BlockCopy(newObj, 0, result, oldStart, newObj.Length);
			Buffer.BlockCopy(data, oldSlotEnd, result, oldStart + newSlot, data.Length - oldSlotEnd);

			WriteUInt32BE(result, 4, (uint)result.Length);
			foreach (var o in f.objects)
			{
				uint start = o.start > target.start ? (uint)(o.start + delta) : o.start;
				uint size = o == target ? (uint)newObj.Length : o.size;
				Buffer.BlockCopy(BitConverter.GetBytes(start), 0, result, o.entry + 8, 4);
				Buffer.BlockCopy(BitConverter.GetBytes(size), 0, result, o.entry + 12, 4);
			}

			Verify(data, result, devices);
			return result;
		}

		static bool RangeEquals(byte[] x, int xStart, byte[] y, int yStart, int length)
		{
			if (length < 0 || xStart + length > x.Length || yStart + length > y.Length) return false;
			for (int i = 0; i < length; i++)
			{
				if (x[xStart + i] != y[yStart + i]) return false;
			}
			return true;
		}

		static bool BytesEqual(byte[] x, byte[] y)
		{
			return x.Length == y.Length && RangeEquals(x, 0, y, 0, x.Length);
		}

		/// <summary>
		/// Re-reads the patched file and checks that only the device list changed.
		/// </summary>
		static void Verify(byte[] original, byte[] patched, IList<string> devices)
		{
			var a = new SerializedFile(original);
			var b = new SerializedFile(patched);
			if (!RangeEquals(original, 0, patched, 0, 4) || !RangeEquals(original, 8, patched, 8, 12)) throw new InvalidDataException("verify: header changed");
			if (a.objects.Count != b.objects.Count) throw new InvalidDataException("verify: object count changed");
			int first = a.objects[0].entry;
			if (!RangeEquals(original, 20, patched, 20, first - 20)) throw new InvalidDataException("verify: metadata before the object table changed");
			if (a.afterObjectTable != b.afterObjectTable || a.dataOffset != b.dataOffset ||
				!RangeEquals(original, a.afterObjectTable, patched, b.afterObjectTable, (int)a.dataOffset - a.afterObjectTable))
			{
				throw new InvalidDataException("verify: metadata after the object table changed");
			}

			var spans = new List<KeyValuePair<uint, uint>>();
			for (int i = 0; i < a.objects.Count; i++)
			{
				ObjectInfo oa = a.objects[i], ob = b.objects[i];
				if (oa.pathId != ob.pathId || oa.classId != ob.classId) throw new InvalidDataException("verify: object identity changed");
				if (ob.start % Align != 0) throw new InvalidDataException("verify: object " + ob.pathId + " is not aligned");
				spans.Add(new KeyValuePair<uint, uint>(ob.start, ob.start + ob.size));
				byte[] bytesA = a.ObjectBytes(oa), bytesB = b.ObjectBytes(ob);
				if (oa.classId == BuildSettingsClassId)
				{
					int sa, ea, sb, eb;
					LocateVrDevices(bytesA, out sa, out ea);
					List<string> written = LocateVrDevices(bytesB, out sb, out eb);
					if (written.Count != devices.Count) throw new InvalidDataException("verify: device list is wrong");
					for (int d = 0; d < written.Count; d++)
					{
						if (written[d] != devices[d]) throw new InvalidDataException("verify: device list is wrong");
					}
					if (sa != sb || !RangeEquals(bytesA, 0, bytesB, 0, sa) ||
						bytesA.Length - ea != bytesB.Length - eb || !RangeEquals(bytesA, ea, bytesB, eb, bytesA.Length - ea))
					{
						throw new InvalidDataException("verify: BuildSettings changed outside the device list");
					}
				}
				else if (!BytesEqual(bytesA, bytesB))
				{
					throw new InvalidDataException("verify: object " + oa.pathId + " changed");
				}
			}
			spans.Sort((x, y) => x.Key != y.Key ? x.Key.CompareTo(y.Key) : x.Value.CompareTo(y.Value));
			for (int i = 0; i + 1 < spans.Count; i++)
			{
				if (spans[i].Value > spans[i + 1].Key) throw new InvalidDataException("verify: objects overlap");
			}
		}
	}
}
