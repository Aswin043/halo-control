using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Halo
{
    static class NightLight
    {
        const string StateName = "windows.data.bluelightreduction.bluelightreductionstate";
        const string StateKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$" +
            StateName + "\\" + StateName;
        static readonly byte[] Header = { 0x43, 0x42, 1, 0 };
        static readonly byte[] Envelope = { 0x43, 0x42, 1, 0, 0x0A, 2, 1, 0, 0x2A, 6 };

        public static bool Read()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(StateKey))
                return Decode(ReadData(key)).Enabled;
        }

        public static bool Toggle()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(StateKey, true))
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    byte[] original = ReadData(key);
                    var state = Decode(original);
                    if (!state.Usable) throw new InvalidOperationException("Windows reports Night light unavailable on this display.");
                    var next = Encode(state, !state.Enabled);
                    if (!ReadData(key).SequenceEqual(original)) continue;
                    key.SetValue("Data", next, RegistryValueKind.Binary);
                    return Decode(ReadData(key)).Enabled;
                }
            }
            throw new InvalidOperationException("Night light changed elsewhere. Try the toggle again.");
        }

        static byte[] ReadData(RegistryKey key)
        {
            var data = key == null ? null : key.GetValue("Data") as byte[];
            if (data == null) throw new InvalidOperationException("This Windows session has no compatible Night light state.");
            return data;
        }

        sealed class State
        {
            public ulong Written;
            public bool Enabled, Usable = true;
            public readonly SortedDictionary<int, Field> Fields = new SortedDictionary<int, Field>();
        }

        sealed class Field
        {
            public readonly int Type;
            public readonly byte[] Value;
            public Field(int type, byte[] value) { Type = type; Value = value; }
        }

        static State Decode(byte[] data)
        {
            using (var input = new MemoryStream(data, false))
            using (var reader = new BinaryReader(input))
            {
                Expect(reader, Envelope);
                var state = new State { Written = ReadUnsigned(reader) };
                Expect(reader, new byte[] { 0x2A, 0x2B, 0x0E });
                int length = checked((int)ReadUnsigned(reader));
                if (length < 5 || length > 1024 || input.Length - input.Position != length + 3)
                    throw new InvalidDataException("Unsupported Night light state size.");
                long end = input.Position + length;
                Expect(reader, Header);
                int previous = 0, fieldHeader;
                while ((fieldHeader = reader.ReadByte()) != 0)
                {
                    int type = fieldHeader & 31;
                    int delta = fieldHeader >> 5;
                    int id = delta == 6 ? reader.ReadByte() : delta == 7 ? reader.ReadUInt16() : previous + delta;
                    long start = input.Position;
                    ulong value;
                    if (type == 2 || type == 3 || type == 14) value = reader.ReadByte();
                    else if ((type >= 4 && type <= 6) || (type >= 15 && type <= 17)) value = ReadUnsigned(reader);
                    else throw new InvalidDataException("Unsupported Night light field type.");
                    int size = checked((int)(input.Position - start));
                    state.Fields.Add(id, new Field(type, data.Skip((int)start).Take(size).ToArray()));
                    if (id == 0 && type == 16)
                    {
                        if (value != 0) throw new InvalidDataException("Unsupported Night light status.");
                        state.Enabled = true;
                    }
                    if (id == 30 && type == 2) state.Usable = value != 0;
                    if ((id == 0 || id == 10) && type != 16 || id == 20 && type != 6 || id == 30 && type != 2)
                        throw new InvalidDataException("Unexpected Night light field type.");
                    previous = id;
                }
                if (input.Position != end) throw new InvalidDataException("Unexpected Night light payload.");
                Expect(reader, new byte[] { 0, 0, 0 });
                return state;
            }
        }

        static byte[] Encode(State state, bool enabled)
        {
            if (enabled) state.Fields[0] = new Field(16, new byte[] { 0 });
            else state.Fields.Remove(0);
            var now = DateTimeOffset.UtcNow;
            state.Fields[10] = new Field(16, new byte[] { 2 });
            using (var stamp = new MemoryStream())
            {
                WriteUnsigned(stamp, (ulong)now.ToFileTime());
                state.Fields[20] = new Field(6, stamp.ToArray());
            }
            using (var inner = new MemoryStream())
            using (var output = new MemoryStream())
            {
                inner.Write(Header, 0, Header.Length);
                int previous = 0;
                foreach (var field in state.Fields)
                {
                    int id = field.Key;
                    int delta = id - previous;
                    if (delta <= 5) inner.WriteByte((byte)((delta << 5) | field.Value.Type));
                    else
                    {
                        inner.WriteByte((byte)((id <= 255 ? 0xC0 : 0xE0) | field.Value.Type));
                        inner.WriteByte((byte)id);
                        if (id > 255) inner.WriteByte((byte)(id >> 8));
                    }
                    inner.Write(field.Value.Value, 0, field.Value.Value.Length);
                    previous = id;
                }
                inner.WriteByte(0);
                output.Write(Envelope, 0, Envelope.Length);
                WriteUnsigned(output, Math.Max(checked(state.Written + 2), (ulong)now.ToUnixTimeSeconds()));
                output.WriteByte(0x2A);
                output.WriteByte(0x2B);
                output.WriteByte(0x0E);
                WriteUnsigned(output, (ulong)inner.Length);
                inner.WriteTo(output);
                output.Write(new byte[3], 0, 3);
                return output.ToArray();
            }
        }

        static void Expect(BinaryReader reader, byte[] expected)
        {
            if (!reader.ReadBytes(expected.Length).SequenceEqual(expected))
                throw new InvalidDataException("Unsupported Night light CloudStore format.");
        }

        static ulong ReadUnsigned(BinaryReader reader)
        {
            ulong result = 0;
            for (int shift = 0; shift <= 63; shift += 7)
            {
                byte value = reader.ReadByte();
                if (shift == 63 && value > 1) break;
                result |= (ulong)(value & 127) << shift;
                if (value < 128) return result;
            }
            throw new InvalidDataException("Invalid Night light value.");
        }

        static void WriteUnsigned(Stream stream, ulong value)
        {
            while (value >= 128)
            {
                stream.WriteByte((byte)(value | 128));
                value >>= 7;
            }
            stream.WriteByte((byte)value);
        }
    }
}
